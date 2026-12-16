using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace Toolbox.Extension.DataStudio.Core;

/// <summary>
/// Pure-.NET 8 <see cref="XDocument"/>-based XML ↔ <see cref="JsonNode"/> converter.
/// Maps XML attributes to <c>@attr</c>, mixed/attributed text to <c>#text</c>,
/// and repeated sibling elements to JSON arrays.
/// </summary>
public static class XmlCodec
{
    public static JsonNode? Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        XDocument doc = XDocument.Parse(input.TrimStart('\uFEFF'), LoadOptions.None);
        if (doc.Root is null)
        {
            return null;
        }

        var rootWrapper = new JsonObject
        {
            [doc.Root.Name.LocalName] = ConvertElement(doc.Root)
        };
        return rootWrapper;
    }

    private static JsonNode? ConvertElement(XElement element)
    {
        List<XAttribute> attrs = element.Attributes()
            .Where(a => !a.IsNamespaceDeclaration)
            .ToList();
        List<XElement> childElements = element.Elements().ToList();

        string directText = string.Concat(
            element.Nodes()
                .OfType<XText>()
                .Select(t => t.Value))
            .Trim();

        // Pure leaf element (no attributes, no child elements)
        if (attrs.Count == 0 && childElements.Count == 0)
        {
            if (directText.Length == 0)
            {
                return null;
            }

            return InferScalar(directText);
        }

        var obj = new JsonObject();

        // Map attributes as @attrName
        foreach (XAttribute attr in attrs)
        {
            obj["@" + attr.Name.LocalName] = JsonValue.Create(attr.Value);
        }

        // Map child elements, grouping repeated local names into JsonArrays
        var grouped = new Dictionary<string, List<XElement>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (XElement child in childElements)
        {
            string name = child.Name.LocalName;
            if (!grouped.TryGetValue(name, out List<XElement>? list))
            {
                list = new List<XElement>();
                grouped[name] = list;
                order.Add(name);
            }
            list.Add(child);
        }

        foreach (string name in order)
        {
            List<XElement> list = grouped[name];
            if (list.Count == 1)
            {
                obj[name] = ConvertElement(list[0]);
            }
            else
            {
                var arr = new JsonArray();
                foreach (XElement item in list)
                {
                    arr.Add(ConvertElement(item));
                }
                obj[name] = arr;
            }
        }

        // Preserve text content as #text when attributes or child elements are also present
        if (directText.Length > 0)
        {
            obj["#text"] = InferScalar(directText);
        }

        return obj;
    }

    private static JsonNode? InferScalar(string text)
    {
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return JsonValue.Create(true);
        }

        if (text.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return JsonValue.Create(false);
        }

        if (!HasLeadingZeroInteger(text) &&
            long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long longVal))
        {
            return JsonValue.Create(longVal);
        }

        if (!HasLeadingZeroInteger(text) &&
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double dblVal) &&
            !double.IsNaN(dblVal) && !double.IsInfinity(dblVal))
        {
            return JsonValue.Create(dblVal);
        }

        return JsonValue.Create(text);
    }

    private static bool HasLeadingZeroInteger(string s)
    {
        int start = s.Length > 0 && (s[0] == '-' || s[0] == '+') ? 1 : 0;
        return s.Length > start + 1 && s[start] == '0' && char.IsDigit(s[start + 1]);
    }

    // ==================== EMITTER ====================

    public static string Emit(
        JsonNode? node,
        string rootName = "root",
        string arrayItemName = "item",
        bool minify = false)
    {
        XElement rootElement;
        if (node is JsonObject rootObj &&
            rootObj.Count == 1)
        {
            KeyValuePair<string, JsonNode?> single = rootObj.First();
            if (!single.Key.StartsWith('@') && !single.Key.StartsWith('#') && single.Value is JsonObject)
            {
                rootElement = BuildElement(SanitizeXmlName(single.Key, rootName), single.Value, arrayItemName);
            }
            else
            {
                rootElement = BuildElement(SanitizeXmlName(rootName, "root"), node, arrayItemName);
            }
        }
        else
        {
            rootElement = BuildElement(SanitizeXmlName(rootName, "root"), node, arrayItemName);
        }

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), rootElement);
        var settings = new XmlWriterSettings
        {
            Indent = !minify,
            IndentChars = "  ",
            NewLineChars = "\n",
            OmitXmlDeclaration = false,
            Encoding = Encoding.UTF8
        };

        var sb = new StringBuilder();
        using (var writer = XmlWriter.Create(sb, settings))
        {
            doc.Save(writer);
        }

        // Normalize XmlWriter's UTF-16 declaration when writing into StringBuilder to clean utf-8
        return sb.ToString().Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"", StringComparison.OrdinalIgnoreCase);
    }

    private static XElement BuildElement(string name, JsonNode? node, string arrayItemName)
    {
        var element = new XElement(name);
        if (node is null)
        {
            return element;
        }

        if (node is JsonValue scalar)
        {
            element.Value = FormatScalarText(scalar);
            return element;
        }

        if (node is JsonArray arr)
        {
            string itemTag = SanitizeXmlName(arrayItemName, "item");
            foreach (JsonNode? item in arr)
            {
                element.Add(BuildElement(itemTag, item, arrayItemName));
            }
            return element;
        }

        if (node is JsonObject obj)
        {
            foreach (KeyValuePair<string, JsonNode?> kv in obj)
            {
                if (kv.Key.StartsWith('@') && kv.Key.Length > 1)
                {
                    string attrName = SanitizeXmlName(kv.Key[1..], "attr");
                    string attrVal = kv.Value is JsonValue av ? FormatScalarText(av) : (kv.Value?.ToJsonString() ?? string.Empty);
                    element.SetAttributeValue(attrName, attrVal);
                }
                else if (kv.Key == "#text")
                {
                    if (kv.Value is JsonValue tv)
                    {
                        element.Add(new XText(FormatScalarText(tv)));
                    }
                    else if (kv.Value is not null)
                    {
                        element.Add(new XText(kv.Value.ToJsonString()));
                    }
                }
                else
                {
                    string childTag = SanitizeXmlName(kv.Key, "field");
                    if (kv.Value is JsonArray childArr)
                    {
                        foreach (JsonNode? item in childArr)
                        {
                            element.Add(BuildElement(childTag, item, arrayItemName));
                        }
                    }
                    else
                    {
                        element.Add(BuildElement(childTag, kv.Value, arrayItemName));
                    }
                }
            }
        }

        return element;
    }

    private static string FormatScalarText(JsonValue val)
    {
        using var doc = JsonDocument.Parse(val.ToJsonString());
        JsonElement el = doc.RootElement;
        return el.ValueKind switch
        {
            JsonValueKind.Null => string.Empty,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.String => el.GetString() ?? string.Empty,
            _ => el.GetRawText()
        };
    }

    private static string SanitizeXmlName(string candidate, string fallback)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return fallback;
        }

        var sb = new StringBuilder(candidate.Length);
        for (int i = 0; i < candidate.Length; i++)
        {
            char c = candidate[i];
            bool valid = i == 0
                ? (char.IsLetter(c) || c == '_')
                : (char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.');
            if (valid)
            {
                sb.Append(c);
            }
            else if (i == 0 && char.IsDigit(c))
            {
                sb.Append('_').Append(c);
            }
            else
            {
                sb.Append('_');
            }
        }

        string result = sb.ToString();
        return result.Length == 0 ? fallback : result;
    }
}
