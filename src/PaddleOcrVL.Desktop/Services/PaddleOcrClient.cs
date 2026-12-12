using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using PaddleOcrVL.Desktop.Models;

namespace PaddleOcrVL.Desktop.Services;

public sealed record OcrRecognitionResult(string Text, string RawText, TimeSpan Elapsed);

public sealed class PaddleOcrClient
{
    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    public async Task<OcrRecognitionResult> RecognizeAsync(
        string serverBaseUrl,
        byte[] imageBytes,
        OcrTaskMode mode,
        AppSettings settings,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        byte[] preparedPng = ResizeImageIfNeeded(imageBytes, settings.MaxImageSide);
        string base64 = Convert.ToBase64String(preparedPng);
        string dataUrl = $"data:image/png;base64,{base64}";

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
            max_tokens = 4096
        };

        string json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync(
            $"{serverBaseUrl}/v1/chat/completions",
            content,
            cancellationToken);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"识别请求失败（HTTP {(int)response.StatusCode}）：{body}");
        }

        using var doc = JsonDocument.Parse(body);
        string raw = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? string.Empty;

        string cleaned = CleanModelOutput(raw);
        string finalText = mode.Key == OcrTaskMode.Table.Key && settings.ConvertTableToMarkdown
            ? OtslTableConverter.ConvertIfOtsl(cleaned)
            : cleaned;

        sw.Stop();
        return new OcrRecognitionResult(finalText, cleaned, sw.Elapsed);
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

    private static byte[] ResizeImageIfNeeded(byte[] inputBytes, int maxSide)
    {
        if (maxSide < 512)
        {
            maxSide = 2048;
        }

        using var ms = new MemoryStream(inputBytes);
        using var img = System.Drawing.Image.FromStream(ms);

        if (img.Width <= maxSide && img.Height <= maxSide)
        {
            using var outMs = new MemoryStream();
            img.Save(outMs, System.Drawing.Imaging.ImageFormat.Png);
            return outMs.ToArray();
        }

        double scale = Math.Min((double)maxSide / img.Width, (double)maxSide / img.Height);
        int newW = Math.Max(1, (int)Math.Round(img.Width * scale));
        int newH = Math.Max(1, (int)Math.Round(img.Height * scale));

        using var resized = new Bitmap(newW, newH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(img, 0, 0, newW, newH);
        }

        using var finalMs = new MemoryStream();
        resized.Save(finalMs, System.Drawing.Imaging.ImageFormat.Png);
        return finalMs.ToArray();
    }
}
