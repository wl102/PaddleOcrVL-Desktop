using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;
using PaddleOcrVL.Desktop.Models;

namespace PaddleOcrVL.Desktop.Services;

public sealed record OcrRecognitionResult(
    string Text,
    string RawText,
    TimeSpan Elapsed,
    TimeSpan FirstTokenLatency,
    bool StoppedByRepetitionGuard);

public sealed class PaddleOcrClient
{
    private readonly HttpClient _httpClient = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    public async Task<OcrRecognitionResult> RecognizeStreamAsync(
        string serverBaseUrl,
        byte[] imageBytes,
        OcrTaskMode mode,
        AppSettings settings,
        Action<string>? onPartialText = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        TimeSpan firstTokenLatency = TimeSpan.Zero;

        byte[] preparedJpeg = PrepareCompactJpeg(imageBytes, settings.MaxImageSide);
        string base64 = Convert.ToBase64String(preparedJpeg);
        string dataUrl = $"data:image/jpeg;base64,{base64}";

        var payload = new
        {
            model = "PaddleOCR-VL-1.8-0.9B",
            messages = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new
                        {
                            type = "image_url",
                            image_url = new { url = dataUrl }
                        },
                        new
                        {
                            type = "text",
                            text = mode.Prompt
                        }
                    }
                }
            },
            temperature = 0.0,
            repeat_penalty = 1.08,
            max_tokens = 2048,
            stream = true
        };

        string json = JsonSerializer.Serialize(payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{serverBaseUrl}/v1/chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            string errBody = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"识别请求失败（HTTP {(int)response.StatusCode}）：{errBody}");
        }

        var sb = new StringBuilder(1024);
        bool stoppedByGuard = false;
        var lastUiPush = TimeSpan.Zero;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            string data = line[5..].Trim();
            if (data == "[DONE]")
            {
                break;
            }

            string? delta = ExtractDeltaText(data);
            if (string.IsNullOrEmpty(delta))
            {
                continue;
            }

            if (firstTokenLatency == TimeSpan.Zero)
            {
                firstTokenLatency = sw.Elapsed;
            }

            sb.Append(delta);

            // Detect degenerate repetition loops on complex desktop screenshots and break early
            if (sb.Length >= 160 && TryDetectRepetitionTail(sb, out int trimLength))
            {
                sb.Length = trimLength;
                stoppedByGuard = true;
                onPartialText?.Invoke(CleanModelOutput(sb.ToString()));
                break;
            }

            if (onPartialText is not null && (sw.Elapsed - lastUiPush).TotalMilliseconds >= 60)
            {
                lastUiPush = sw.Elapsed;
                onPartialText(CleanModelOutput(sb.ToString()));
            }
        }

        string cleaned = CleanModelOutput(sb.ToString());
        string finalText = mode.Key == OcrTaskMode.Table.Key && settings.ConvertTableToMarkdown
            ? OtslTableConverter.ConvertIfOtsl(cleaned)
            : cleaned;

        sw.Stop();
        if (firstTokenLatency == TimeSpan.Zero)
        {
            firstTokenLatency = sw.Elapsed;
        }

        return new OcrRecognitionResult(finalText, cleaned, sw.Elapsed, firstTokenLatency, stoppedByGuard);
    }

    private static string? ExtractDeltaText(string jsonData)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonData);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
                return null;
            }

            var choice = choices[0];
            if (choice.TryGetProperty("delta", out var delta) &&
                delta.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.String)
            {
                return content.GetString();
            }
        }
        catch
        {
            // Ignore malformed SSE chunk
        }

        return null;
    }

    /// <summary>
    /// Checks whether the trailing text is repeating the same pattern (len 8..80) >= 5 consecutive times.
    /// </summary>
    private static bool TryDetectRepetitionTail(StringBuilder sb, out int trimLength)
    {
        trimLength = sb.Length;
        string text = sb.ToString();
        int len = text.Length;
        int maxPattern = Math.Min(80, len / 5);

        for (int pLen = 8; pLen <= maxPattern; pLen++)
        {
            ReadOnlySpan<char> unit = text.AsSpan(len - pLen, pLen);
            int repeats = 1;
            int cursor = len - pLen;

            while (cursor >= pLen && text.AsSpan(cursor - pLen, pLen).SequenceEqual(unit))
            {
                repeats++;
                cursor -= pLen;
                if (repeats >= 5)
                {
                    // Keep only one clean copy of the repeated unit
                    trimLength = cursor + pLen;
                    return true;
                }
            }
        }

        return false;
    }

    private static string CleanModelOutput(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        return raw
            .Replace("</s>", string.Empty, StringComparison.Ordinal)
            .Replace("<|end_of_sentence|>", string.Empty, StringComparison.Ordinal)
            .Trim();
    }

    private static byte[] PrepareCompactJpeg(byte[] inputBytes, int maxSide)
    {
        if (maxSide < 512)
        {
            maxSide = 1440;
        }

        using var ms = new MemoryStream(inputBytes);
        using var img = System.Drawing.Image.FromStream(ms);

        Bitmap target;
        bool disposeTarget = false;

        if (img.Width <= maxSide && img.Height <= maxSide)
        {
            target = new Bitmap(img.Width, img.Height, PixelFormat.Format24bppRgb);
            disposeTarget = true;
            using var g = Graphics.FromImage(target);
            g.Clear(System.Drawing.Color.White);
            g.DrawImage(img, 0, 0, img.Width, img.Height);
        }
        else
        {
            double scale = Math.Min((double)maxSide / img.Width, (double)maxSide / img.Height);
            int newW = Math.Max(1, (int)Math.Round(img.Width * scale));
            int newH = Math.Max(1, (int)Math.Round(img.Height * scale));

            target = new Bitmap(newW, newH, PixelFormat.Format24bppRgb);
            disposeTarget = true;
            using var g = Graphics.FromImage(target);
            g.Clear(System.Drawing.Color.White);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(img, 0, 0, newW, newH);
        }

        try
        {
            using var outMs = new MemoryStream();
            var jpegEncoder = ImageCodecInfo.GetImageEncoders()
                .FirstOrDefault(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);

            if (jpegEncoder is not null)
            {
                using var encParams = new EncoderParameters(1);
                encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                target.Save(outMs, jpegEncoder, encParams);
            }
            else
            {
                target.Save(outMs, System.Drawing.Imaging.ImageFormat.Jpeg);
            }

            return outMs.ToArray();
        }
        finally
        {
            if (disposeTarget)
            {
                target.Dispose();
            }
        }
    }
}
