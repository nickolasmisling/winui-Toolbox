using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Toolbox.Extension.DocumentStudio.Core;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Toolbox.Extension.DocumentStudio.Ocr;

public sealed record OcrLanguageInfo(string LanguageTag, string DisplayName);

/// <summary>
/// Offline Windows OCR adapter wrapping <see cref="OcrEngine"/> and <see cref="BitmapDecoder"/>.
/// Handles missing OCR language packs gracefully with a clear diagnostic message.
/// </summary>
public static class WindowsOcrService
{
    public static IReadOnlyList<OcrLanguageInfo> GetAvailableLanguages()
    {
        try
        {
            return OcrEngine.AvailableRecognizerLanguages
                .Select(l => new OcrLanguageInfo(l.LanguageTag, l.DisplayName))
                .ToList();
        }
        catch
        {
            return Array.Empty<OcrLanguageInfo>();
        }
    }

    public static bool IsOcrAvailable() => GetAvailableLanguages().Count > 0;

    public static async Task<ExtractionResult> RecognizeImageAsync(
        string imagePath,
        string? preferredLanguageTag = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            throw new FileNotFoundException($"Image file not found: '{imagePath}'.", imagePath);
        }

        var sw = Stopwatch.StartNew();
        OcrEngine engine = CreateEngine(preferredLanguageTag);

        byte[] bytes = await File.ReadAllBytesAsync(imagePath, cancellationToken).ConfigureAwait(false);
        using var memStream = new MemoryStream(bytes);
        using IRandomAccessStream winRtStream = memStream.AsRandomAccessStream();

        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(winRtStream).AsTask(cancellationToken).ConfigureAwait(false);
        uint maxDim = OcrEngine.MaxImageDimension;
        uint width = decoder.PixelWidth;
        uint height = decoder.PixelHeight;

        var transform = new BitmapTransform();
        if (width > maxDim || height > maxDim)
        {
            double scale = Math.Min((double)maxDim / width, (double)maxDim / height);
            transform.ScaledWidth = Math.Max(1, (uint)Math.Floor(width * scale));
            transform.ScaledHeight = Math.Max(1, (uint)Math.Floor(height * scale));
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.DoNotColorManage).AsTask(cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        OcrResult ocrResult = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken).ConfigureAwait(false);

        var wordBoxes = new List<WordBox>();
        var lines = new List<string>();
        foreach (OcrLine line in ocrResult.Lines)
        {
            lines.Add(line.Text);
            foreach (OcrWord word in line.Words)
            {
                wordBoxes.Add(new WordBox(
                    word.Text,
                    word.BoundingRect.X,
                    word.BoundingRect.Y,
                    word.BoundingRect.Width,
                    word.BoundingRect.Height));
            }
        }

        string text = lines.Count > 0
            ? string.Join(Environment.NewLine, lines)
            : (ocrResult.Text ?? string.Empty);

        sw.Stop();

        var result = new ExtractionResult
        {
            SourcePath = imagePath,
            Kind = DocumentKind.Image,
            Method = ExtractionMethod.WindowsOcr,
            DetectedLanguage = engine.RecognizerLanguage.LanguageTag,
            ElapsedMs = sw.ElapsedMilliseconds,
            CharCount = text.Length
        };

        result.Pages.Add(new ExtractedPage
        {
            PageNumber = 1,
            Text = text,
            WordBoxes = wordBoxes
        });

        if (string.IsNullOrWhiteSpace(text))
        {
            result.Warnings.Add($"Windows OCR ({engine.RecognizerLanguage.DisplayName}) completed but detected no text in the image.");
        }

        return result;
    }

    private static OcrEngine CreateEngine(string? preferredLanguageTag)
    {
        if (!string.IsNullOrWhiteSpace(preferredLanguageTag))
        {
            var lang = new Language(preferredLanguageTag);
            if (OcrEngine.IsLanguageSupported(lang))
            {
                OcrEngine? specific = OcrEngine.TryCreateFromLanguage(lang);
                if (specific is not null)
                {
                    return specific;
                }
            }
        }

        OcrEngine? profileEngine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (profileEngine is not null)
        {
            return profileEngine;
        }

        Language? firstAvailable = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
        if (firstAvailable is not null)
        {
            OcrEngine? fallback = OcrEngine.TryCreateFromLanguage(firstAvailable);
            if (fallback is not null)
            {
                return fallback;
            }
        }

        throw new InvalidOperationException(
            "No Windows OCR language pack is installed or enabled for your profile. " +
            "Install a language with Optical Character Recognition in Windows Settings → Time & language → Language & region.");
    }
}
