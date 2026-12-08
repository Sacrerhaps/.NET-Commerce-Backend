using System.Text.Json;
using SkiaSharp;

namespace CommerceBackend.Seed;

/// <summary>
/// Draws simple placeholder pictures (flat shapes, no photos) for every product in Data/products.json.
///   placeholder-images --products src/CommerceBackend.Web/Data/products.json --content src/CommerceBackend.Web/Data/Seed/content-seed.json \
///                      --out src/CommerceBackend.Web/wwwroot
/// Writes the files named by each product's "images" paths, for example /img/product/aster-executive-bundle/1.webp,
/// and the banner and logo pictures that the seed content refers to (every "/img/..." path in content-seed.json).
/// </summary>
public static class PlaceholderImagesCommand
{
    public const string Name = "placeholder-images";

    const int Width = 960, Height = 720;

    sealed record Item(string Slug, string Name, string Category, List<string>? Images);

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        string? products = null, content = null, outDir = null;
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            if (args[i] == "--products") products = args[i + 1];
            else if (args[i] == "--content") content = args[i + 1];
            else if (args[i] == "--out") outDir = args[i + 1];
            else { error.WriteLine($"Unknown option: {args[i]}"); return 1; }
        }
        if (products is null || outDir is null || !File.Exists(products))
        {
            error.WriteLine("Usage: placeholder-images --products <products.json> --out <wwwroot folder>");
            return 1;
        }

        var items = JsonSerializer.Deserialize<List<Item>>(File.ReadAllText(products), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        var written = 0;
        foreach (var item in items)
        {
            var index = 0;
            foreach (var path in item.Images ?? [])
            {
                var file = Path.Combine(outDir, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, Draw(item, index++));
                written++;
            }
        }
        if (content is not null && File.Exists(content))
        {
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(content), "\"(/img/[A-Za-z0-9_./-]+\\.(?:webp|jpg|png))\""))
            {
                var path = m.Groups[1].Value;
                var file = Path.Combine(outDir, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(file)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, DrawBanner(path));
                written++;
            }
        }
        output.WriteLine($"Wrote {written} images.");
        return 0;
    }

    static byte[] DrawBanner(string path)
    {
        var logo = path.Contains("/refs/", StringComparison.Ordinal);
        var (w, h) = logo ? (240, 80) : (1600, 640);
        var hue = Math.Abs(path.GetHashCode(StringComparison.Ordinal) % 360);
        using var bitmap = new SKBitmap(w, h);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColor.FromHsl(hue, 25, logo ? 92 : 82));
        using var shape = new SKPaint { Color = SKColor.FromHsl(hue, 30, logo ? 60 : 55), IsAntialias = true };
        if (logo) canvas.DrawRoundRect(20, 20, 200, 40, 10, 10, shape);
        else
        {
            canvas.DrawRect(0, h * 0.7f, w, h * 0.3f, shape);
            canvas.DrawRect(w * 0.25f, h * 0.35f, w * 0.5f, 28, shape);
        }
        using var image = SKImage.FromBitmap(bitmap);
        var format = path.EndsWith(".png", StringComparison.Ordinal) ? SKEncodedImageFormat.Png
            : path.EndsWith(".jpg", StringComparison.Ordinal) ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Webp;
        using var data = image.Encode(format, 80);
        return data.ToArray();
    }

    static byte[] Draw(Item item, int variant)
    {
        var hue = Math.Abs(item.Category.GetHashCode(StringComparison.Ordinal) * 37 % 360);
        var shade = Math.Abs(item.Slug.GetHashCode(StringComparison.Ordinal) * 17 % 40);
        using var bitmap = new SKBitmap(Width, Height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColor.FromHsl(hue, 22, variant == 0 ? 90 : 84));
        using var floor = new SKPaint { Color = SKColor.FromHsl(hue, 18, 78), IsAntialias = true };
        canvas.DrawRect(0, Height * 0.74f, Width, Height * 0.26f, floor);
        using var body = new SKPaint { Color = SKColor.FromHsl(hue, 35, 30 + shade / 2f), IsAntialias = true };
        using var accent = new SKPaint { Color = SKColor.FromHsl(hue, 30, 55 + shade / 2f), IsAntialias = true };
        using var shadow = new SKPaint { Color = new SKColor(0, 0, 0, 40), IsAntialias = true };
        canvas.DrawOval(Width / 2f, Height * 0.80f, 300, 24, shadow);

        var name = item.Name.ToLowerInvariant();
        if (name.Contains("bundle")) Bundle(canvas, body, accent, variant);
        else if (name.Contains("chair") && !name.Contains("arm")) Chair(canvas, body, accent, variant);
        else if (name.Contains("sofa") || name.Contains("armchair")) Sofa(canvas, body, accent, name.Contains("armchair"));
        else if (name.Contains("stool") || name.Contains("pouf")) Stool(canvas, body, accent, name.Contains("pouf"));
        else Table(canvas, body, accent, variant);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Webp, 80);
        return data.ToArray();
    }

    static void Bundle(SKCanvas c, SKPaint body, SKPaint accent, int variant)
    {
        c.DrawRect(180, 330, 600, 40, body);            // desk top
        c.DrawRect(210, 370, 36, 230, accent);           // legs
        c.DrawRect(714, 370, 36, 230, accent);
        c.DrawRect(560, 370, 150, 200, accent);          // drawer unit
        if (variant == 1) c.DrawRect(90, 430, 70, 170, body); // tower
        else c.DrawRect(780, 430, 100, 170, body);       // credenza end
    }

    static void Chair(SKCanvas c, SKPaint body, SKPaint accent, int variant)
    {
        c.DrawRoundRect(340, 150, 280, 250, 40, 40, body);   // back
        c.DrawRoundRect(320, 400, 320, 60, 24, 24, accent);  // seat
        c.DrawRect(468, 460, 24, 130, body);                 // post
        c.DrawRect(360, 590, 240, 18, body);                 // base
        if (variant == 1) c.DrawRect(300, 380, 30, 80, body); // arm
        else c.DrawRect(630, 380, 30, 80, body);
    }

    static void Sofa(SKCanvas c, SKPaint body, SKPaint accent, bool single)
    {
        var w = single ? 380f : 640f;
        var x = (Width - w) / 2;
        c.DrawRoundRect(x, 300, w, 170, 30, 30, body);       // back
        c.DrawRoundRect(x + 30, 420, w - 60, 90, 24, 24, accent); // cushion
        c.DrawRoundRect(x - 20, 380, 60, 140, 24, 24, body); // arms
        c.DrawRoundRect(x + w - 40, 380, 60, 140, 24, 24, body);
        c.DrawRect(x + 20, 520, 20, 50, accent);
        c.DrawRect(x + w - 40, 520, 20, 50, accent);
    }

    static void Table(SKCanvas c, SKPaint body, SKPaint accent, int variant)
    {
        if (variant == 0) c.DrawOval(Width / 2f, 400, 260, 70, body);
        else c.DrawRoundRect(230, 360, 500, 70, 30, 30, body);
        c.DrawRect(Width / 2f - 130, 430, 20, 160, accent);
        c.DrawRect(Width / 2f + 110, 430, 20, 160, accent);
    }

    static void Stool(SKCanvas c, SKPaint body, SKPaint accent, bool pouf)
    {
        if (pouf) { c.DrawRoundRect(340, 360, 280, 230, 90, 90, body); return; }
        c.DrawOval(Width / 2f, 300, 130, 36, body);
        c.DrawRect(Width / 2f - 100, 320, 16, 270, accent);
        c.DrawRect(Width / 2f + 84, 320, 16, 270, accent);
        c.DrawRect(Width / 2f - 100, 470, 200, 12, accent);
    }
}
