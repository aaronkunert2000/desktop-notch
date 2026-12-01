using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Notch.Services;

/// <summary>Inhaltsblöcke für die Claude-API (Messages-Format).</summary>
public sealed record AnalysisInput(IReadOnlyList<JsonNode> Blocks);

/// <summary>
/// Bereitet eine Datei für Claude auf: PDF nativ, Bilder (bei Bedarf verkleinert), Text und DOCX als Text.
/// Alles andere: nur Name, Größe und Typ.
/// </summary>
public static class FileAnalyzer
{
    private const long MaxPdfBytes = 20L * 1024 * 1024;
    private const long MaxRawImageBytes = 3_500_000;     // darüber wird verkleinert (API-Limit 5 MB je Bild)
    private const int MaxImageEdge = 1568;
    private const int MaxTextChars = 100_000;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".json", ".xml", ".html", ".htm", ".log", ".yml", ".yaml", ".ini",
        ".cs", ".py", ".js", ".ts", ".sql", ".tex", ".ps1", ".bat",
    };

    public static AnalysisInput Build(string path)
    {
        var info = new FileInfo(path);
        var ext = info.Extension.ToLowerInvariant();
        var blocks = new List<JsonNode>();

        if (ext == ".pdf")
        {
            if (info.Length > MaxPdfBytes)
                throw new InvalidOperationException($"PDF zu groß für die Analyse ({info.Length / 1048576.0:0.#} MB, max. 20 MB)");
            blocks.Add(new JsonObject
            {
                ["type"] = "document",
                ["source"] = new JsonObject
                {
                    ["type"] = "base64",
                    ["media_type"] = "application/pdf",
                    ["data"] = Convert.ToBase64String(File.ReadAllBytes(path)),
                },
            });
        }
        else if (ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".tif" or ".tiff")
        {
            blocks.Add(ImageBlock(path, ext, info.Length));
        }
        else if (TextExtensions.Contains(ext))
        {
            blocks.Add(TextBlock(info.Name, Truncate(File.ReadAllText(path))));
        }
        else if (ext == ".docx")
        {
            blocks.Add(TextBlock(info.Name, Truncate(ReadDocx(path))));
        }
        else
        {
            blocks.Add(TextBlock(info.Name,
                $"(Inhalt nicht lesbar) Dateityp {ext}, Größe {info.Length / 1024.0:0.#} KB."));
        }

        return new AnalysisInput(blocks);
    }

    private static JsonNode TextBlock(string name, string content) => new JsonObject
    {
        ["type"] = "text",
        ["text"] = $"Dateiname: {name}\n\n{content}",
    };

    private static string Truncate(string s) =>
        s.Length <= MaxTextChars ? s : s[..MaxTextChars] + "\n[… gekürzt]";

    private static JsonNode ImageBlock(string path, string ext, long length)
    {
        byte[] data;
        string media;
        if (length <= MaxRawImageBytes && ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp")
        {
            data = File.ReadAllBytes(path);
            media = ext switch { ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp", _ => "image/jpeg" };
        }
        else
        {
            data = ToScaledJpeg(path);
            media = "image/jpeg";
        }

        return new JsonObject
        {
            ["type"] = "image",
            ["source"] = new JsonObject
            {
                ["type"] = "base64",
                ["media_type"] = media,
                ["data"] = Convert.ToBase64String(data),
            },
        };
    }

    private static byte[] ToScaledJpeg(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();

        var scale = Math.Min(1.0, (double)MaxImageEdge / Math.Max(image.PixelWidth, image.PixelHeight));
        BitmapSource source = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;

        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static string ReadDocx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml")
                    ?? throw new InvalidOperationException("DOCX enthält keinen Text (word/document.xml fehlt)");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        var xml = reader.ReadToEnd();
        xml = Regex.Replace(xml, "</w:p>", "\n");
        xml = Regex.Replace(xml, "<[^>]+>", "");
        return WebUtility.HtmlDecode(xml);
    }
}
