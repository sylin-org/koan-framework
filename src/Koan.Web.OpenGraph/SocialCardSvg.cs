using System.Globalization;
using System.Text;
using System.Xml;
using Koan.Web.Http;
using Microsoft.AspNetCore.Http;

namespace Koan.Web.OpenGraph;

/// <summary>
/// Input model for rendering a deterministic hairline-ruled SVG social preview card (default <c>1200×630</c>).
/// </summary>
public sealed record SocialCardVisual(
    string Title,
    string? Subtitle = null,
    string? Eyebrow = null,
    string? SiteName = null,
    IReadOnlyList<(string Label, string Value)>? Specs = null,
    string AccentColor = "#e5a93c",
    string BackgroundColor = "#0b0c0d",
    string BorderColor = "#23262a",
    string InkColor = "#e4e2dc",
    int Width = 1200,
    int Height = 630);

/// <summary>
/// NativeAOT-safe, dependency-free SVG social card renderer (<c>image/svg+xml; charset=utf-8</c>, default <c>1200×630</c>).
/// </summary>
public static class SocialCardSvg
{
    private const int DefaultWidth = 1200;
    private const int DefaultHeight = 630;
    private const int MinDimension = 240;
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string SvgContentType = "image/svg+xml; charset=utf-8";
    private const string SansFont = "ui-sans-serif, system-ui, -apple-system, Segoe UI, Roboto, Helvetica, Arial, sans-serif";
    private const string MonoFont = "ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Renders <paramref name="card"/> as an XML-escaped SVG document using native layout coordinates
    /// (<c>viewBox="0 0 {w} {h}"</c>, clamping <see cref="SocialCardVisual.Width"/> and
    /// <see cref="SocialCardVisual.Height"/> to at least <c>240</c>), wrapping long titles across up to
    /// 3 lines and laying out up to 4 bottom spec cells. Line widths and cuts count text elements (grapheme
    /// clusters), so emoji and combining sequences are never split; characters XML 1.0 cannot carry are dropped
    /// (controls) or replaced with U+FFFD, so rendering does not throw on any input string.
    /// </summary>
    public static string RenderSvg(SocialCardVisual card)
    {
        ArgumentNullException.ThrowIfNull(card);

        var w = Math.Max(MinDimension, card.Width);
        var h = Math.Max(MinDimension, card.Height);
        var sx = w / (double)DefaultWidth;
        var sy = h / (double)DefaultHeight;
        var s = Math.Min(sx, sy);

        var pad = Scale(36, s);
        var innerPad = Scale(36, s);
        var frameW = w - (2 * pad);
        var frameH = h - (2 * pad);
        var frameRight = w - pad;
        var frameBottom = h - pad;
        var accentHeight = Math.Max(2, Scale(3, s));

        var headerY = pad + Scale(72, sy);
        var headerTextY = pad + Scale(44, sy);
        var contentLeft = pad + innerPad;
        var contentRight = frameRight - innerPad;

        var titleStartY = headerY + Scale(88, sy);
        var titleLineHeight = Math.Max(12, Scale(68, s));
        var titleFontSize = Math.Max(10, Scale(54, s)).ToString(CultureInfo.InvariantCulture);

        var subtitleGap = Scale(14, sy);
        var subtitleLineHeight = Math.Max(8, Scale(34, s));
        var subtitleFontSize = Math.Max(8, Scale(24, s)).ToString(CultureInfo.InvariantCulture);

        var specTopY = frameBottom - Scale(104, sy);
        var cellTextOffset = Scale(32, s);
        var specLabelY = specTopY + Scale(36, sy);
        var specValueY = specTopY + Scale(72, sy);

        var eyebrowFontSize = Math.Max(7, Scale(15, s)).ToString(CultureInfo.InvariantCulture);
        var siteNameFontSize = Math.Max(8, Scale(18, s)).ToString(CultureInfo.InvariantCulture);
        var specLabelFontSize = Math.Max(7, Scale(13, s)).ToString(CultureInfo.InvariantCulture);
        var specValueFontSize = Math.Max(8, Scale(22, s)).ToString(CultureInfo.InvariantCulture);
        var eyebrowLetterSpacing = FormatScale(2.0, s);
        var specLetterSpacing = FormatScale(1.5, s);

        var accent = SanitizeXml(card.AccentColor, "#e5a93c");
        var background = SanitizeXml(card.BackgroundColor, "#0b0c0d");
        var border = SanitizeXml(card.BorderColor, "#23262a");
        var ink = SanitizeXml(card.InkColor, "#e4e2dc");

        var titleLines = WrapLines(SanitizeXml(card.Title), maxCharsPerLine: 34, maxLines: 3);
        var subtitleLines = string.IsNullOrWhiteSpace(card.Subtitle)
            ? Array.Empty<string>()
            : WrapLines(SanitizeXml(card.Subtitle), maxCharsPerLine: 68, maxLines: 2);

        using var buffer = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = Utf8NoBom,
            Indent = true,
            OmitXmlDeclaration = false,
        };

        var wStr = w.ToString(CultureInfo.InvariantCulture);
        var hStr = h.ToString(CultureInfo.InvariantCulture);

        using (var writer = XmlWriter.Create(buffer, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("svg", SvgNamespace);
            writer.WriteAttributeString("width", wStr);
            writer.WriteAttributeString("height", hStr);
            writer.WriteAttributeString("viewBox", $"0 0 {wStr} {hStr}");
            writer.WriteAttributeString("role", "img");
            writer.WriteAttributeString("aria-label", SanitizeXml(card.Title));

            // Canvas background & outer hairline frame
            WriteRect(writer, 0, 0, w, h, fill: background);
            WriteRect(writer, pad, pad, frameW, frameH, fill: "none", stroke: border, strokeWidth: "1");
            WriteRect(writer, pad, pad, frameW, accentHeight, fill: accent);

            // Header bar
            WriteLine(writer, pad, headerY, frameRight, headerY, border);
            if (!string.IsNullOrWhiteSpace(card.Eyebrow))
            {
                WriteText(writer, contentLeft, headerTextY, SanitizeXml(card.Eyebrow), MonoFont, eyebrowFontSize, "600", accent, letterSpacing: eyebrowLetterSpacing);
            }

            if (!string.IsNullOrWhiteSpace(card.SiteName))
            {
                WriteText(writer, contentRight, headerTextY, SanitizeXml(card.SiteName), SansFont, siteNameFontSize, "500", ink, fillOpacity: "0.72", textAnchor: "end");
            }

            // Title (up to 3 lines)
            for (var i = 0; i < titleLines.Count; i++)
            {
                WriteText(
                    writer,
                    contentLeft,
                    titleStartY + (i * titleLineHeight),
                    titleLines[i],
                    SansFont,
                    titleFontSize,
                    "700",
                    ink);
            }

            // Subtitle (up to 2 lines)
            if (subtitleLines.Count > 0)
            {
                var subtitleStartY = titleStartY + (Math.Max(1, titleLines.Count) * titleLineHeight) + subtitleGap;
                for (var i = 0; i < subtitleLines.Count; i++)
                {
                    WriteText(
                        writer,
                        contentLeft,
                        subtitleStartY + (i * subtitleLineHeight),
                        subtitleLines[i],
                        SansFont,
                        subtitleFontSize,
                        "400",
                        ink,
                        fillOpacity: "0.75");
                }
            }

            // Bottom spec band (up to 4 cells)
            WriteLine(writer, pad, specTopY, frameRight, specTopY, border);
            if (card.Specs is { Count: > 0 })
            {
                var count = Math.Min(card.Specs.Count, 4);
                var cellWidth = (double)frameW / count;
                for (var i = 0; i < count; i++)
                {
                    var cellX = pad + (i * cellWidth);
                    if (i > 0)
                    {
                        var lineX = (int)Math.Round(cellX);
                        WriteLine(writer, lineX, specTopY, lineX, frameBottom, border);
                    }

                    var (label, value) = card.Specs[i];
                    var textX = (int)Math.Round(cellX) + cellTextOffset;
                    WriteText(writer, textX, specLabelY, Truncate(SanitizeXml(label), 24), MonoFont, specLabelFontSize, "600", accent, letterSpacing: specLetterSpacing);
                    WriteText(writer, textX, specValueY, Truncate(SanitizeXml(value), 28), SansFont, specValueFontSize, "600", ink);
                }
            }

            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        return Utf8NoBom.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Serves <paramref name="card"/> as <c>image/svg+xml; charset=utf-8</c> with optional conditional
    /// <c>ETag</c> short-circuiting via <see cref="KoanConditionalGet"/>.
    /// </summary>
    public static IResult ServeSvg(HttpContext context, SocialCardVisual card, string? etag = null)
        => ServeSvg(context, card, etag, KoanConditionalGet.DefaultCacheControl);

    /// <summary>
    /// Serves <paramref name="card"/> as <c>image/svg+xml; charset=utf-8</c>, stamping <paramref name="cacheControl"/>
    /// on both the <c>200</c> and the <c>304</c> when <paramref name="etag"/> is given. Pass
    /// <see cref="KoanConditionalGet.PublicRevalidate"/> to let shared caches store a reader-independent card, or
    /// <c>null</c> to leave <c>Cache-Control</c> untouched.
    /// </summary>
    public static IResult ServeSvg(HttpContext context, SocialCardVisual card, string? etag, string? cacheControl)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(card);

        if (!string.IsNullOrWhiteSpace(etag) &&
            KoanConditionalGet.TryNotModified(context, etag, cacheControl) is { } notModified)
        {
            return notModified;
        }

        return Results.Content(RenderSvg(card), SvgContentType, Utf8NoBom);
    }

    // Wrapping and truncation count and cut text elements (extended grapheme clusters), never UTF-16 units, so an
    // emoji, a ZWJ sequence, a flag or a base letter with its combining marks is never split.
    private static IReadOnlyList<string> WrapLines(string text, int maxCharsPerLine, int maxLines)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<string>();
        }

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return Array.Empty<string>();
        }

        var lines = new List<string>(maxLines);
        var current = new StringBuilder();
        var currentElements = 0;
        var wordIndex = 0;

        while (wordIndex < words.Length && lines.Count < maxLines)
        {
            var word = words[wordIndex];
            var wordElements = TextElementCount(word);
            if (currentElements == 0)
            {
                if (wordElements > maxCharsPerLine)
                {
                    lines.Add(TakeTextElements(word, maxCharsPerLine - 1) + "…");
                    wordIndex++;
                }
                else
                {
                    current.Append(word);
                    currentElements = wordElements;
                    wordIndex++;
                }
            }
            else if (currentElements + 1 + wordElements <= maxCharsPerLine)
            {
                current.Append(' ').Append(word);
                currentElements += 1 + wordElements;
                wordIndex++;
            }
            else
            {
                lines.Add(current.ToString());
                current.Clear();
                currentElements = 0;
            }
        }

        if (currentElements > 0 && lines.Count < maxLines)
        {
            lines.Add(current.ToString());
        }

        if (wordIndex < words.Length && lines.Count > 0)
        {
            var last = lines[^1];
            if (!last.EndsWith('…'))
            {
                lines[^1] = TextElementCount(last) >= maxCharsPerLine
                    ? TakeTextElements(last, maxCharsPerLine - 1).TrimEnd() + "…"
                    : last + "…";
            }
        }

        return lines;
    }

    private static string Truncate(string value, int maxChars)
    {
        if (string.IsNullOrEmpty(value) || TextElementCount(value) <= maxChars)
        {
            return value;
        }

        return maxChars <= 1 ? "…" : TakeTextElements(value, maxChars - 1).TrimEnd() + "…";
    }

    private static int TextElementCount(string value)
        => string.IsNullOrEmpty(value) ? 0 : new StringInfo(value).LengthInTextElements;

    /// <summary>Returns the first <paramref name="count"/> text elements of <paramref name="value"/>.</summary>
    private static string TakeTextElements(string value, int count)
    {
        if (count <= 0 || string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var end = 0;
        for (var taken = 0; taken < count && end < value.Length; taken++)
        {
            end += StringInfo.GetNextTextElementLength(value.AsSpan(end));
        }

        return end >= value.Length ? value : value[..end];
    }

    private static void WriteRect(
        XmlWriter writer,
        int x,
        int y,
        int width,
        int height,
        string fill,
        string? stroke = null,
        string? strokeWidth = null)
    {
        writer.WriteStartElement("rect", SvgNamespace);
        writer.WriteAttributeString("x", x.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("y", y.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("width", width.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("height", height.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("fill", fill);
        if (stroke is not null)
        {
            writer.WriteAttributeString("stroke", stroke);
        }
        if (strokeWidth is not null)
        {
            writer.WriteAttributeString("stroke-width", strokeWidth);
        }
        writer.WriteEndElement();
    }

    private static void WriteLine(XmlWriter writer, int x1, int y1, int x2, int y2, string stroke)
    {
        writer.WriteStartElement("line", SvgNamespace);
        writer.WriteAttributeString("x1", x1.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("y1", y1.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("x2", x2.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("y2", y2.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("stroke", stroke);
        writer.WriteAttributeString("stroke-width", "1");
        writer.WriteEndElement();
    }

    private static void WriteText(
        XmlWriter writer,
        int x,
        int y,
        string content,
        string fontFamily,
        string fontSize,
        string fontWeight,
        string fill,
        string? fillOpacity = null,
        string? textAnchor = null,
        string? letterSpacing = null)
    {
        writer.WriteStartElement("text", SvgNamespace);
        writer.WriteAttributeString("x", x.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("y", y.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("font-family", fontFamily);
        writer.WriteAttributeString("font-size", fontSize);
        writer.WriteAttributeString("font-weight", fontWeight);
        writer.WriteAttributeString("fill", fill);
        if (fillOpacity is not null)
        {
            writer.WriteAttributeString("fill-opacity", fillOpacity);
        }
        if (textAnchor is not null)
        {
            writer.WriteAttributeString("text-anchor", textAnchor);
        }
        if (letterSpacing is not null)
        {
            writer.WriteAttributeString("letter-spacing", letterSpacing);
        }
        writer.WriteString(content);
        writer.WriteEndElement();
    }

    /// <summary>
    /// Makes a caller-supplied string safe for <see cref="XmlWriter"/>: keeps well-formed surrogate pairs, drops
    /// C0 controls XML 1.0 forbids (everything below U+0020 except tab, LF and CR), and replaces a lone surrogate,
    /// U+FFFE or U+FFFF with U+FFFD. Every string that reaches the writer passes through here, so rendering never
    /// throws on its input.
    /// </summary>
    private static string SanitizeXml(string? value, string fallback = "")
    {
        if (string.IsNullOrEmpty(value))
        {
            return fallback;
        }

        StringBuilder? sb = null;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsHighSurrogate(ch) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                sb?.Append(ch).Append(value[i + 1]);
                i++;
                continue;
            }

            if (XmlConvert.IsXmlChar(ch))
            {
                sb?.Append(ch);
                continue;
            }

            sb ??= new StringBuilder(value.Length).Append(value, 0, i);
            if (!char.IsControl(ch))
            {
                sb.Append('�');
            }
        }

        return sb?.ToString() ?? value;
    }

    private static int Scale(int baseValue, double factor)
        => (int)Math.Round(baseValue * factor, MidpointRounding.AwayFromZero);

    private static string FormatScale(double baseValue, double factor)
        => Math.Round(baseValue * factor, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture);
}
