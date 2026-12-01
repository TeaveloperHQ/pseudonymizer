using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace Pseudonymizer.Core;

/// <summary>교사에게 그대로 보여 줄 수 있는, 처리할 수 없는 이유.</summary>
public sealed class DocumentException(string message) : Exception(message);

/// <summary>고칠 수 있는 글 조각 하나(문단·칸·속성).</summary>
public abstract class Block
{
    public abstract string Text { get; }
    /// <summary>[start, start+length) 을 바꾼다. 뒤쪽부터 부른다.</summary>
    public abstract void Replace(int start, int length, string value);
    public virtual bool IsAttribute => false;
}

public abstract class Document
{
    public List<Block> Blocks { get; } = new();
    /// <summary>표. [행][열] 의 글. 제목 칸으로 개인정보 열을 찾는 데 쓴다.</summary>
    public List<List<string[]>> Grids { get; } = new();
    public List<string> Notes { get; } = new();
    public abstract void Save(string path);
    /// <summary>가명 사본에서 남으면 안 되는 부속물(작성자·미리보기·그림)을 없앤다.</summary>
    public virtual void Strip() { }
    public string AllText => string.Join("\n", Blocks.Where(b => !b.IsAttribute).Select(b => b.Text));

    public static readonly string[] Extensions = { ".txt", ".md", ".csv", ".tsv", ".xlsx", ".docx", ".pptx", ".hwpx", ".pdf" };

    public static Document Open(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".txt" or ".md" or ".csv" or ".tsv" => new TextDocument(path, ext),
            ".xlsx" or ".docx" or ".pptx" or ".hwpx" => new PackageDocument(path, ext),
            ".pdf" => new PdfTextDocument(path),
            ".hwp" => throw new DocumentException("HWP 는 바로 처리할 수 없습니다. 한글에서 HWPX 로 저장해 주세요."),
            ".xls" or ".doc" or ".ppt" => throw new DocumentException("옛 오피스 형식입니다. xlsx·docx·pptx 로 저장해 주세요."),
            ".xlsm" or ".docm" or ".pptm" => throw new DocumentException("매크로가 든 문서는 처리하지 않습니다. 매크로 없는 형식으로 저장해 주세요."),
            _ => throw new DocumentException($"지원하지 않는 형식입니다: {ext}"),
        };
    }
}

internal sealed class StringBlock(string text) : Block
{
    private string _text = text;
    public override string Text => _text;
    public override void Replace(int start, int length, string value) => _text = _text[..start] + value + _text[(start + length)..];
}

internal sealed class TextDocument : Document
{
    public TextDocument(string path, string ext)
    {
        var text = Detector.Normalize(Decode(File.ReadAllBytes(path)));
        Blocks.Add(new StringBlock(text));
        if (ext is ".csv" or ".tsv") Grids.Add(ParseDelimited(text, ext == ".tsv" ? '\t' : ','));
        else if (text.Contains('\t')) Grids.Add(ParseDelimited(text, '\t'));
    }

    public override void Save(string path) => File.WriteAllText(path, Blocks[0].Text, new UTF8Encoding(true));

    private static string Decode(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(data).TrimStart('﻿'); }
        catch (DecoderFallbackException) { }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // 엑셀이 저장한 CSV 는 대개 CP949
        try { return Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(data); }
        catch (DecoderFallbackException) { throw new DocumentException("글자 인코딩을 알 수 없습니다. UTF-8 로 저장해 주세요."); }
    }

    private static List<string[]> ParseDelimited(string text, char sep)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : '\n';
            if (quoted && i < text.Length)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && cell.Length == 0 && i < text.Length) quoted = true;
            else if (c == sep) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n') { row.Add(cell.ToString().TrimEnd('\r')); cell.Clear(); rows.Add(row.ToArray()); row.Clear(); }
            else cell.Append(c);
        }
        return rows;
    }
}

/// <summary>PDF 는 글만 뽑는다. 서식·그림은 사본에 남지 않는다.</summary>
internal sealed class PdfTextDocument : Document
{
    public PdfTextDocument(string path)
    {
        var sb = new StringBuilder();
        using (var pdf = PdfDocument.Open(path))
        {
            foreach (var page in pdf.GetPages())
            {
                var lines = page.GetWords().GroupBy(w => Math.Round(w.BoundingBox.Bottom / 3)).OrderByDescending(g => g.Key);
                var text = string.Join("\n", lines.Select(l => string.Join(" ", l.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text))));
                if (text.Trim().Length < 5)
                    throw new DocumentException($"{page.Number}쪽에 글자가 없습니다(스캔 문서로 보입니다). 그림 속 글자는 가릴 수 없어 처리하지 않습니다.");
                sb.Append(text).Append("\n\n");
            }
        }
        Blocks.Add(new StringBlock(Detector.Normalize(sb.ToString())));
        Notes.Add("PDF 는 글자만 뽑아 txt 사본을 만듭니다.");
    }

    public override void Save(string path) => File.WriteAllText(path, Blocks[0].Text, new UTF8Encoding(true));
}

/// <summary>xlsx·docx·pptx·hwpx — XML 을 담은 zip. 서식을 건드리지 않고 글만 바꾼다.</summary>
internal sealed class PackageDocument : Document
{
    private static readonly byte[] BlankPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8/5+hHgAHggJ/PchI7wAAAABJRU5ErkJggg==");
    private static readonly HashSet<string> Leaf = new() { "t", "delText", "instrText", "v", "f", "text", "script" };
    private static readonly Regex Media = new(@"\.(png|jpe?g|gif|bmp|tiff?|emf|wmf|svg|webp|ico|jfif)$", RegexOptions.IgnoreCase);
    private static readonly Regex Drop = new(@"(printerSettings\d*\.bin|\.(odttf|ttf|otf|fntdata))$", RegexOptions.IgnoreCase);

    private sealed record Part(string Name, byte[] Raw, XDocument? Xml);
    private readonly List<Part> _parts = new();
    private readonly string _ext;
    private readonly HashSet<string> _blank = new();

    public PackageDocument(string path, string ext)
    {
        _ext = ext;
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(path); }
        catch (InvalidDataException) { throw new DocumentException("문서를 열 수 없습니다. 암호가 걸려 있다면 풀고 다시 저장해 주세요."); }
        using (zip)
        {
            if (zip.Entries.Sum(e => e.Length) > 400L * 1024 * 1024) throw new DocumentException("문서가 너무 큽니다.");
            foreach (var e in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
            {
                using var s = e.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                AddPart(e.FullName, ms.ToArray());
            }
        }
        foreach (var p in _parts.Where(p => p.Xml != null)) Collect(p);
        if (ext == ".xlsx") ReadSheets();
    }

    private void AddPart(string name, byte[] raw)
    {
        var lower = name.ToLowerInvariant();
        if (lower.Contains("vbaproject") || lower.Contains("/embeddings/") || lower.Contains("activex") || lower.EndsWith(".ole"))
            throw new DocumentException("다른 파일(엑셀 개체·매크로 등)이 안에 들어 있어 처리하지 않습니다. 그 개체를 지우고 저장해 주세요.");
        if (lower.Contains("externallinks/"))
            throw new DocumentException("다른 통합 문서에 연결되어 있습니다. 연결을 끊고(값으로 붙여넣기) 저장해 주세요.");

        var looksXml = Regex.IsMatch(lower, @"\.(xml|rels|vml|hpf|rdf)$");
        if (looksXml)
        {
            try
            {
                using var reader = XmlReader.Create(new MemoryStream(raw), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                var xml = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
                if (lower.EndsWith("manifest.xml") && xml.Descendants().Any(x => x.Name.LocalName == "encryption-data"))
                    throw new DocumentException("암호가 걸린 문서입니다. 암호를 풀고 다시 저장해 주세요.");
                _parts.Add(new Part(name, raw, xml));
            }
            catch (XmlException) { throw new DocumentException("문서 안의 일부를 읽을 수 없어 처리하지 않습니다."); }
            return;
        }
        if (Media.IsMatch(lower)) { _blank.Add(name); Notes.Add("그림"); }
        else if (lower.StartsWith("preview/") || Drop.IsMatch(lower)) _blank.Add(name);
        else if (lower is not "mimetype" && !lower.EndsWith(".js"))
            throw new DocumentException($"확인할 수 없는 내용물({Path.GetExtension(name)})이 들어 있어 처리하지 않습니다.");
        _parts.Add(new Part(name, raw, null));
    }

    private static bool IsPara(XElement e) => e.Name.LocalName is "p" or "si" or "is";

    private void Collect(Part part)
    {
        var root = part.Xml!.Root!;
        foreach (var el in root.DescendantsAndSelf())
        {
            foreach (var a in el.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Value.Length > 1))
                Blocks.Add(new AttrBlock(a));
        }
        // 문단 단위로 묶어야 '김'+'민수' 처럼 서식 때문에 쪼개진 이름도 잡힌다.
        var groups = new Dictionary<XElement, List<XText>>();
        foreach (var t in root.DescendantNodes().OfType<XText>())
        {
            if (t.Parent == null || string.IsNullOrWhiteSpace(t.Value)) continue;
            var owner = t.Ancestors().FirstOrDefault(IsPara) ?? t.Parent;
            if (owner != t.Parent && !Leaf.Contains(t.Parent.Name.LocalName)) owner = t.Parent;
            if (!groups.TryGetValue(owner, out var list)) groups[owner] = list = new();
            list.Add(t);
        }
        foreach (var (_, list) in groups) Blocks.Add(new XmlBlock(list));

        // 워드·한글·파워포인트 표
        foreach (var table in root.Descendants().Where(e => e.Name.LocalName == "tbl"))
            Grids.Add(table.Elements().Where(e => e.Name.LocalName == "tr")
                .Select(r => r.Elements().Where(e => e.Name.LocalName == "tc").Select(CellText).ToArray()).ToList());
    }

    private static string CellText(XElement cell) => Detector.Normalize(
        string.Concat(cell.Descendants().Where(e => e.Name.LocalName == "t").SelectMany(e => e.Nodes().OfType<XText>()).Select(x => x.Value)).Trim());

    // ── 엑셀: 숫자로 저장된 학번·전화번호까지 본다 ──

    private void ReadSheets()
    {
        var shared = _parts.FirstOrDefault(p => p.Name.EndsWith("xl/sharedStrings.xml"))?.Xml?.Root?
            .Elements().Where(e => e.Name.LocalName == "si").Select(CellText).ToList() ?? new();
        foreach (var part in Sheets())
        {
            var grid = new List<string[]>();
            foreach (var row in part.Xml!.Descendants().Where(e => e.Name.LocalName == "row"))
            {
                var cells = new SortedDictionary<int, string>();
                var next = 0;
                foreach (var c in row.Elements().Where(e => e.Name.LocalName == "c"))
                {
                    var col = Column((string?)c.Attribute("r")) ?? next;
                    next = col + 1;
                    cells[col] = CellValue(c, shared);
                }
                var width = cells.Count == 0 ? 0 : Math.Min(cells.Keys.Max() + 1, 2000);
                grid.Add(Enumerable.Range(0, width).Select(i => cells.GetValueOrDefault(i, "")).ToArray());
            }
            Grids.Add(grid);
        }
    }

    private IEnumerable<Part> Sheets() => _parts.Where(p => p.Xml != null && Regex.IsMatch(p.Name, @"xl/worksheets/[^/]+\.xml$"));
    private static XElement? V(XElement c) => c.Elements().FirstOrDefault(e => e.Name.LocalName == "v");

    private static string CellValue(XElement c, List<string> shared)
    {
        var type = (string?)c.Attribute("t");
        if (type == "inlineStr") return CellText(c);
        var v = V(c)?.Value ?? "";
        if (type == "s") return int.TryParse(v, out var i) && i >= 0 && i < shared.Count ? shared[i] : "";
        return Detector.Normalize(v.Trim());
    }

    private static int? Column(string? r)
    {
        if (r == null) return null;
        var n = 0;
        foreach (var ch in r.TakeWhile(char.IsLetter)) n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        return n == 0 ? null : n - 1;
    }

    private sealed class AttrBlock(XAttribute attr) : Block
    {
        public XAttribute Attr => attr;
        public override bool IsAttribute => true;
        public override string Text => attr.Value.IsNormalized(NormalizationForm.FormC) ? attr.Value : attr.Value = Detector.Normalize(attr.Value);
        public override void Replace(int start, int length, string value)
        {
            if (attr.Parent?.Name.LocalName == "sheet" && attr.Name.LocalName == "name")
                throw new DocumentException("시트 이름에 개인정보가 있습니다. 시트 이름을 바꾸고 다시 시도해 주세요.");
            attr.Value = attr.Value[..start] + value + attr.Value[(start + length)..];
        }
    }

    private sealed class XmlBlock(List<XText> nodes) : Block
    {
        public override string Text
        {
            get
            {
                foreach (var n in nodes) if (!n.Value.IsNormalized(NormalizationForm.FormC)) n.Value = Detector.Normalize(n.Value);
                return string.Concat(nodes.Select(n => n.Value));
            }
        }

        public override void Replace(int start, int length, string value)
        {
            var pos = 0;
            var written = false;
            foreach (var n in nodes)
            {
                var from = Math.Max(start, pos);
                var to = Math.Min(start + length, pos + n.Value.Length);
                var size = n.Value.Length;
                if (from < to)
                {
                    n.Value = n.Value[..(from - pos)] + (written ? "" : value) + n.Value[(to - pos)..];
                    written = true;
                    var cell = n.Parent?.Name.LocalName == "v" ? n.Parent.Parent : null;
                    // 숫자 칸에 글자를 넣게 되므로 글자 칸으로 바꾼다.
                    if (cell is { } c && c.Name.LocalName == "c" && (string?)c.Attribute("t") is null or "n") c.SetAttributeValue("t", "str");
                    if (n.Parent?.Name.LocalName == "t" && n.Parent.Name.NamespaceName.Contains("openxmlformats"))
                        if (!n.Parent.Name.NamespaceName.Contains("drawingml")) n.Parent.SetAttributeValue(XNamespace.Xml + "space", "preserve");
                }
                pos += size;
            }
        }
    }

    public override void Strip()
    {
        foreach (var p in _parts.Where(p => p.Xml != null))
        {
            var n = p.Name.ToLowerInvariant();
            if (n.StartsWith("docprops/"))
                foreach (var e in p.Xml!.Descendants().Where(e => e.Name.LocalName is "creator" or "lastModifiedBy" or "title" or "subject" or "keywords" or "description" or "category" or "Company" or "Manager" or "lpwstr").ToList())
                    if (!e.HasElements) e.Value = "";
            if (n.EndsWith("content.hpf"))
                foreach (var e in p.Xml!.Descendants().Where(e => e.Name.LocalName is "title" or "creator" || e.Name.LocalName == "meta").ToList())
                    if (!e.HasElements) e.Value = "";
            foreach (var a in p.Xml!.Descendants().Attributes().Where(a => a.Name.LocalName is "author" or "initials" or "lastModifiedBy").ToList())
                a.Value = "";
            foreach (var e in p.Xml.Descendants().Where(e => e.Name.LocalName == "author" && !e.HasElements)) e.Value = "작성자";
        }
        var images = _parts.Count(p => Media.IsMatch(p.Name) && !p.Name.StartsWith("Preview/"));
        Notes.Clear();
        if (images > 0) Notes.Add($"그림 {images}개는 빈 그림으로 바꿨습니다(사진·스캔 속 개인정보 보호).");
        for (var i = 0; i < _parts.Count; i++)
        {
            var p = _parts[i];
            if (!_blank.Contains(p.Name)) continue;
            _parts[i] = p with { Raw = Media.IsMatch(p.Name) ? BlankPng : Array.Empty<byte>() };
        }
    }

    public override void Save(string path)
    {
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        foreach (var p in _parts)
        {
            // HWPX 는 mimetype 이 압축 없이 맨 앞에 있어야 한다. 원래 순서를 지킨다.
            var e = zip.CreateEntry(p.Name, p.Name == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            using var s = e.Open();
            if (p.Xml == null) { s.Write(p.Raw); continue; }
            using var w = XmlWriter.Create(s, new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = false });
            p.Xml.Save(w);
        }
    }
}
