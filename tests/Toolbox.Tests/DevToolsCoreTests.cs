using System.Text.RegularExpressions;
using Toolbox.Extension.DevTools.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class DevToolsCoreTests
{
    [Fact]
    public void TextDiffEngine_LineDiff_IgnoreWhitespaceCase_AndCanonicalJson()
    {
        var left = "alpha\nbeta\ngamma\ndelta";
        var right = "alpha\nBETA-MOD\ngamma\nepsilon\nzeta";

        var diff = TextDiffEngine.ComputeDiff(left, right);
        Assert.True(diff.HasDifferences);
        Assert.Equal(2, diff.ModifiedCount); // beta -> BETA-MOD and delta -> epsilon
        Assert.Equal(1, diff.AddedCount);    // zeta
        Assert.Equal(0, diff.RemovedCount);
        Assert.Equal(2, diff.UnchangedCount); // alpha, gamma
        Assert.Contains(diff.Rows, r => r.Kind == DiffLineKind.Unchanged && r.LeftText == "alpha");
        Assert.Contains(diff.Rows, r => r.Kind == DiffLineKind.Unchanged && r.LeftText == "gamma");
        Assert.Equal(diff.AddedCount + diff.RemovedCount + diff.ModifiedCount + diff.UnchangedCount, diff.TotalRows);

        // Ignore whitespace & case
        var wsLeft = "  Hello   World  \nSecond Line";
        var wsRight = "hello world\nSECOND   LINE";
        var wsDiff = TextDiffEngine.ComputeDiff(wsLeft, wsRight, new DiffOptions
        {
            IgnoreWhitespace = true,
            IgnoreCase = true
        });
        Assert.False(wsDiff.HasDifferences);
        Assert.Equal(2, wsDiff.UnchangedCount);

        // Canonical JSON diff ignores key ordering and formatting
        var jsonA = """{"z": 1, "a": {"d": true, "b": [1, 2]}, "m": "ok"}""";
        var jsonB = """
        {
          "m": "ok",
          "a": { "b": [1, 2], "d": true },
          "z": 1
        }
        """;
        var canonical = TextDiffEngine.ComputeDiff(jsonA, jsonB, new DiffOptions { CanonicalJson = true });
        Assert.True(canonical.UsedCanonicalJson);
        Assert.Null(canonical.Warning);
        Assert.False(canonical.HasDifferences);

        // Invalid JSON warns gracefully without crashing
        var invalidCanonical = TextDiffEngine.ComputeDiff("{bad json", jsonB, new DiffOptions { CanonicalJson = true });
        Assert.False(invalidCanonical.UsedCanonicalJson);
        Assert.NotNull(invalidCanonical.Warning);
    }

    [Fact]
    public void RegexLabService_MatchesGroupsReplace_BuiltInRecipes_AndRedosTimeout()
    {
        // Named groups + line/column + replace
        var eval = RegexLabService.Evaluate(
            @"(?<key>\w+)=(?<val>\d+)",
            "first=10\nsecond=25",
            RegexOptions.None,
            replacement: "${key}:[${val}]");

        Assert.True(eval.IsValid);
        Assert.False(eval.TimedOut);
        Assert.Equal(2, eval.Matches.Count);
        Assert.Equal(1, eval.Matches[0].Line);
        Assert.Equal(1, eval.Matches[0].Column);
        Assert.Equal(2, eval.Matches[1].Line);
        Assert.Equal("second", eval.Matches[1].Groups.Single(g => g.Name == "key").Value);
        Assert.Equal("25", eval.Matches[1].Groups.Single(g => g.Name == "val").Value);
        Assert.Equal("first:[10]\nsecond:[25]", eval.ReplacedOutput);

        // Every built-in recipe must compile and match at least once on its own sample input
        Assert.NotEmpty(RegexLabService.Recipes);
        foreach (var recipe in RegexLabService.Recipes)
        {
            var r = RegexLabService.Evaluate(recipe.Pattern, recipe.SampleInput, recipe.RecommendedOptions, recipe.SampleReplacement);
            Assert.True(r.IsValid, $"Recipe '{recipe.Id}' failed: {r.ErrorMessage}");
            Assert.NotEmpty(r.Matches);
        }

        // Invalid syntax returns clean error
        var bad = RegexLabService.Evaluate("[unclosed", "abc");
        Assert.False(bad.IsValid);
        Assert.NotNull(bad.ErrorMessage);

        // Catastrophic backtracking triggers ReDoS timeout cleanly
        var redos = RegexLabService.Evaluate(
            @"(a+)+$",
            new string('a', 35) + "!",
            RegexOptions.None,
            timeout: TimeSpan.FromMilliseconds(50));
        Assert.False(redos.IsValid);
        Assert.True(redos.TimedOut);
    }

    [Fact]
    public void JwtInspectorService_DecodesValidExpiredBearerAndInvalidTokens()
    {
        var fixedNow = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

        var validJwt = JwtInspectorService.CreateSampleJwt(expired: false, now: fixedNow);
        var validResult = JwtInspectorService.Inspect("Bearer " + validJwt, now: fixedNow);
        Assert.True(validResult.IsValid);
        Assert.Equal(JwtValidityStatus.Valid, validResult.Status);
        Assert.Equal("HS256", validResult.Algorithm);
        Assert.Equal("JWT", validResult.TokenType);
        Assert.Equal("usr_98421", validResult.Subject);
        Assert.Contains("toolbox-api", validResult.Audience);
        Assert.True(validResult.SignatureByteLength > 0);
        Assert.Contains(validResult.Claims, c => c.Section == "Payload" && c.Name == "exp");

        var expiredJwt = JwtInspectorService.CreateSampleJwt(expired: true, now: fixedNow);
        var expiredResult = JwtInspectorService.Inspect($"\"{expiredJwt}\"", now: fixedNow);
        Assert.True(expiredResult.IsValid);
        Assert.Equal(JwtValidityStatus.Expired, expiredResult.Status);

        var malformed = JwtInspectorService.Inspect("not.a.valid.jwt.token", now: fixedNow);
        Assert.False(malformed.IsValid);
        Assert.Equal(JwtValidityStatus.Invalid, malformed.Status);
    }

    [Fact]
    public async Task EncodingHashService_CodecsHashesUuidUlidAndTimestamps()
    {
        const string sample = "Hello WinUI Toolbox! <a&b> 100% ✓";

        // Base64 & Base64Url
        var b64 = EncodingHashService.Base64Encode(sample);
        Assert.Equal(sample, EncodingHashService.Base64Decode(b64));
        var b64Url = EncodingHashService.Base64UrlEncode(sample);
        Assert.DoesNotContain('+', b64Url);
        Assert.DoesNotContain('/', b64Url);
        Assert.DoesNotContain('=', b64Url);
        Assert.Equal(sample, EncodingHashService.Base64UrlDecode(b64Url));

        // URL, HTML, Hex
        Assert.Equal(sample, EncodingHashService.UrlDecode(EncodingHashService.UrlEncode(sample)));
        Assert.Equal(sample, EncodingHashService.HtmlDecode(EncodingHashService.HtmlEncode(sample)));
        var hex = EncodingHashService.HexEncode("ABC", uppercase: true);
        Assert.Equal("414243", hex);
        Assert.Equal("ABC", EncodingHashService.HexDecode("0x41 42:43"));

        // Hashes: known RFC/FIPS digests for "abc"
        var hashes = EncodingHashService.ComputeTextHashes("abc");
        Assert.Equal("900150983cd24fb0d6963f7d28e17f72", hashes.Md5);
        Assert.Equal("a9993e364706816aba3e25717850c26c9cd0d89d", hashes.Sha1);
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hashes.Sha256);
        Assert.Equal(128, hashes.Sha512.Length);

        // Streaming file hash matches text hash
        var tempFile = Path.Combine(Path.GetTempPath(), $"toolbox-hash-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(tempFile, "abc");
            var fileHashes = await EncodingHashService.ComputeFileHashesAsync(tempFile);
            Assert.Equal(hashes.Sha256, fileHashes.Sha256);
            Assert.Equal(hashes.Md5, fileHashes.Md5);
            Assert.Equal(3, fileHashes.ByteCount);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }

        // UUID v4 & ULID
        var uuid = EncodingHashService.GenerateUuidV4();
        Assert.True(Guid.TryParse(uuid, out _));
        var ts = new DateTimeOffset(2026, 3, 15, 10, 20, 30, 456, TimeSpan.Zero);
        var ulid = EncodingHashService.GenerateUlid(ts);
        Assert.Equal(26, ulid.Length);
        Assert.True(EncodingHashService.TryExtractUlidTimestamp(ulid, out var extractedTs));
        Assert.Equal(ts.ToUnixTimeMilliseconds(), extractedTs.ToUnixTimeMilliseconds());

        // Timestamp parsing (seconds, ms, ISO-8601)
        var secParsed = EncodingHashService.ParseTimestamp("1700000000", now: ts);
        Assert.True(secParsed.IsValid);
        Assert.Equal(1700000000L, secParsed.UnixSeconds);

        var msParsed = EncodingHashService.ParseTimestamp("1700000000123", now: ts);
        Assert.True(msParsed.IsValid);
        Assert.Equal(1700000000123L, msParsed.UnixMilliseconds);

        var isoParsed = EncodingHashService.ParseTimestamp("2026-03-15T10:20:30Z", now: ts);
        Assert.True(isoParsed.IsValid);
        Assert.Equal(2026, isoParsed.UtcDateTime.Year);
    }

    [Fact]
    public void ColorContrastService_ParsesHexRgbHsl_AndComputesWcagRatios()
    {
        // Pure black on white => 21:1 AAA
        var black = ColorContrastService.ParseColor("#000");
        var white = ColorContrastService.ParseColor("#FFFFFF");
        var bw = ColorContrastService.EvaluateContrast(black, white);
        Assert.InRange(bw.ContrastRatio, 20.99, 21.01);
        Assert.True(bw.PassAaNormal);
        Assert.True(bw.PassAaLarge);
        Assert.True(bw.PassAaaNormal);
        Assert.Equal("AAA", bw.RatingLabel);

        // Low contrast yellow on white => Fail
        var yellow = ColorContrastService.ParseColor("#FCE100");
        var low = ColorContrastService.EvaluateContrast(yellow, white);
        Assert.False(low.PassAaNormal);
        Assert.False(low.PassAaLarge);
        Assert.Equal("Fail", low.RatingLabel);

        // RGB & HSL parsing + roundtrip
        var rgb = ColorContrastService.ParseColor("rgb(0, 120, 212)");
        Assert.Equal("#0078D4", rgb.ToHexRgb());
        var hsl = ColorContrastService.RgbToHsl(rgb);
        var roundTrip = ColorContrastService.HslToRgb(hsl.H, hsl.S, hsl.L);
        Assert.InRange(Math.Abs(roundTrip.R - rgb.R), 0, 2);
        Assert.InRange(Math.Abs(roundTrip.G - rgb.G), 0, 2);
        Assert.InRange(Math.Abs(roundTrip.B - rgb.B), 0, 2);

        Assert.True(ColorContrastService.TryParseColor("hsl(206, 100%, 42%)", out var parsedHsl, out _));
        Assert.Equal(255, parsedHsl.A);
        Assert.False(ColorContrastService.TryParseColor("not-a-color", out _, out var err));
        Assert.NotNull(err);
    }

    [Fact]
    public void CronInspectorService_ParsesExpressionsAliasesShorthandsAndNextRuns()
    {
        var from = new DateTimeOffset(2026, 6, 1, 8, 30, 0, TimeSpan.Zero); // Monday June 1, 2026 08:30 UTC

        // Weekdays at 09:00
        var weekdays = CronInspectorService.Inspect("0 9 * * 1-5", from: from, nextRunCount: 5);
        Assert.True(weekdays.IsValid);
        Assert.Contains("09:00", weekdays.HumanDescription);
        Assert.Contains("Monday through Friday", weekdays.HumanDescription);
        Assert.Equal(5, weekdays.NextRuns.Count);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero), weekdays.NextRuns[0]);
        Assert.Equal(new DateTimeOffset(2026, 6, 5, 9, 0, 0, TimeSpan.Zero), weekdays.NextRuns[4]);
        Assert.All(weekdays.NextRuns, dt => Assert.NotEqual(DayOfWeek.Saturday, dt.DayOfWeek));
        Assert.All(weekdays.NextRuns, dt => Assert.NotEqual(DayOfWeek.Sunday, dt.DayOfWeek));

        // Shorthand @daily
        var daily = CronInspectorService.Inspect("@daily", from: from, nextRunCount: 3);
        Assert.True(daily.IsValid);
        Assert.Equal("0 0 * * *", daily.NormalizedExpression);
        Assert.Equal(new DateTimeOffset(2026, 6, 2, 0, 0, 0, TimeSpan.Zero), daily.NextRuns[0]);

        // Month & DOW aliases
        var aliases = CronInspectorService.Inspect("30 14 1 JAN,JUL MON", from: from, nextRunCount: 2);
        Assert.True(aliases.IsValid);
        Assert.Equal(2, aliases.NextRuns.Count);

        // Impossible calendar date (Feb 31) returns clean error
        var feb31 = CronInspectorService.Inspect("0 0 31 2 *", from: from, nextRunCount: 5);
        Assert.False(feb31.IsValid);
        Assert.NotNull(feb31.ErrorMessage);

        // Wrong field count
        var bad = CronInspectorService.Inspect("* * *", from: from);
        Assert.False(bad.IsValid);
    }
}
