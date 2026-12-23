using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Alexish.Archive;

internal sealed class WorkspaceOfficePreview(ArchiveStore store)
{
    private const long MaxPackage = 512L * 1024 * 1024;
    private const int MaxPart = 6 * 1024 * 1024;
    private const int MaxSections = 100;
    private const int MaxRows = 64;
    private const int MaxColumns = 20;
    private const int WordBlocksPerSection = 30;
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Slide = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string Strict = "http://purl.oclc.org/ooxml/";
    private readonly SemaphoreSlim readers = new(2,2);

    internal sealed record Preview(string Format, string[] Sections, int Index, bool Truncated, IReadOnlyList<Block> Blocks,int RowsPage=0,bool MoreRows=false);
    internal sealed record Block(string Type, string? Text = null, string[][]? Rows = null, string? Image = null,TextRun[]? Runs=null);
    internal sealed record TextRun(string Text,bool Bold=false,bool Italic=false,bool Underline=false);
    private sealed record Link(string Type, string Path);

    public async Task<Preview?> Read(Guid id,int index,CancellationToken cancel,int rowsPage=0)
    {
        if (index is < 0 or >= MaxSections || rowsPage is <0 or >20_000)
            throw new ArgumentOutOfRangeException(nameof(index));
        var attachment = await store.FileInfo(ArchiveStore.Human,id);
        if (attachment is null || attachment.Size is <= 0 or > MaxPackage) return null;
        var format = Path.GetExtension(attachment.Name).ToLowerInvariant();
        if (format is not (".docx" or ".xlsx" or ".pptx")) return null;

        await readers.WaitAsync(cancel);
        try
        {
            await using var blob = File.OpenRead(Path.Combine(store.BlobDirectory,attachment.Sha256));
            if (blob.Length!=attachment.Size ||
                Convert.ToHexStringLower(await SHA256.HashDataAsync(blob,cancel))!=attachment.Sha256) return null;
            blob.Position = 0;
            using var zip = new ZipArchive(blob,ZipArchiveMode.Read);
            if (zip.Entries.Count>8192) return null;
            var package = new Package(zip,cancel);
            var root = (await package.Links("")).Values.FirstOrDefault(link=>link.Type=="officeDocument");
            if (root is null || await package.Part(root.Path) is not { } main) return null;
            var output = new Content();
            if (format==".docx")
            {
                if (!Matches(main,"document",Word,"wordprocessingml") || main.Element(main.Name.Namespace+"body") is not { } body) return null;
                var blocks=WordContent(body).Take(MaxSections*WordBlocksPerSection+1).ToArray();
                var sections=Math.Clamp((blocks.Length+WordBlocksPerSection-1)/WordBlocksPerSection,1,MaxSections);
                if(index>=sections || rowsPage!=0)return null;
                output.Truncated=blocks.Length>MaxSections*WordBlocksPerSection;
                await WordBlocks(blocks.Skip(index*WordBlocksPerSection).Take(WordBlocksPerSection),output,package,root.Path);
                return new("docx",Enumerable.Range(1,sections).Select(number=>number.ToString()).ToArray(),index,output.Truncated,output.Blocks);
            }
            return await SectionPreview(format,package,root.Path,main,index,output,rowsPage);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or XmlException or NotSupportedException)
        {
            return null;
        }
        finally { readers.Release(); }
    }

    private static bool Matches(XElement element,string name,XNamespace standard,string strictType) =>
        element.Name==standard+name || element.Name==XName.Get(name,Strict+strictType+"/main");

    private static async Task<Preview?> SectionPreview(string format,Package package,string path,XElement main,int index,Content output,int rowsPage)
    {
        var sheets = format==".xlsx";
        if (sheets ? !Matches(main,"workbook",Sheet,"spreadsheetml") : rowsPage!=0 || !Matches(main,"presentation",Slide,"presentationml")) return null;
        var ns = main.Name.Namespace;
        var links = await package.Links(path);
        var ordered = main.Element(ns+(sheets ? "sheets" : "sldIdLst"))?.Elements(ns+(sheets ? "sheet" : "sldId")) ?? [];
        var sections = new List<(string Name,string Path)>();
        foreach (var section in ordered)
        {
            if (sheets && (string?)section.Attribute("state") is "hidden" or "veryHidden") continue;
            var reference = (string?)section.Attribute(XName.Get("id",Package.Relationships)) ??
                (string?)section.Attribute(XName.Get("id",Package.StrictRelationships));
            if (reference is null || !links.TryGetValue(reference,out var link) || link.Type!=(sheets ? "worksheet" : "slide")) continue;
            if (sections.Count==MaxSections) { output.Truncated = true; break; }
            sections.Add((sheets ? output.Label((string?)section.Attribute("name") ?? "") : $"Слайд {sections.Count+1}",link.Path));
        }
        if (index>=sections.Count || await package.Part(sections[index].Path) is not { } selected) return null;
        var moreRows=false;
        if (sheets)
        {
            if (!Matches(selected,"worksheet",Sheet,"spreadsheetml")) return null;
            var shared = links.Values.FirstOrDefault(link=>link.Type=="sharedStrings");
            var strings = shared is null ? null : await package.Part(shared.Path);
            if (shared is not null && strings is null) output.Truncated = true;
            moreRows=SheetRows(selected,strings,output,rowsPage);
            var drawings = await package.Links(sections[index].Path);
            foreach (var drawing in drawings.Values.Where(link=>rowsPage==0 && link.Type=="drawing").Take(4))
                if (await package.Part(drawing.Path) is { } elements)
                    await package.Images(elements,drawing.Path,output);
        }
        else
        {
            if (!Matches(selected,"sld",Slide,"presentationml")) return null;
            await SlideBlocks(selected,output,package,sections[index].Path);
        }
        return new(format[1..],sections.Select(section=>section.Name).ToArray(),index,output.Truncated,output.Blocks,rowsPage,moreRows);
    }

    private static IEnumerable<XElement> WordContent(XElement parent)
    {
        var ns=parent.Name.Namespace;
        foreach(var item in parent.Elements())
        {
            if(item.Name==ns+"p" || item.Name==ns+"tbl")yield return item;
            else if(item.Name==ns+"sdt" && item.Element(ns+"sdtContent") is { } content)
                foreach(var block in WordContent(content))yield return block;
        }
    }

    private static async Task WordBlocks(IEnumerable<XElement> blocks,Content output,Package package,string path)
    {
        foreach (var item in blocks)
        {
            var ns=item.Name.Namespace;
            if (output.Full) { output.Truncated = true; return; }
            if (item.Name==ns+"p")
            {
                var style = (string?)item.Element(ns+"pPr")?.Element(ns+"pStyle")?.Attribute(ns+"val");
                output.WordText(item,style is "Title" || style?.StartsWith("Heading",StringComparison.OrdinalIgnoreCase)==true);
                await package.Images(item,path,output);
            }
            else if (item.Name==ns+"tbl")
                output.Table(item.Elements(ns+"tr").Select(row=>row.Elements(ns+"tc").Select(cell=>
                    CellText(cell.Elements(ns+"p"),ns,output,true))));
        }
    }

    private static string Paragraph(XElement paragraph,XNamespace ns,Content output,int maximum,bool word = false)
    {
        return output.Prefix(paragraph.Descendants().Where(part=>part.Name.Namespace==ns &&
            (part.Name.LocalName is "t" or "tab" or "br" or "cr") &&
            (!word || !part.Ancestors(ns+"del").Any()))
            .Select(part=>part.Name.LocalName switch { "t"=>part.Value,"tab"=>"\t",_=>"\n" }),maximum);
    }

    private static string CellText(IEnumerable<XElement> paragraphs,XNamespace ns,Content output,bool word = false) =>
        output.Prefix(paragraphs.SelectMany(paragraph=>new[]{Paragraph(paragraph,ns,output,500,word),"\n"}),501).TrimEnd('\n');

    private static bool SheetRows(XElement sheet,XElement? shared,Content output,int rowsPage)
    {
        var ns = sheet.Name.Namespace;
        var strings = shared?.Elements(shared.Name.Namespace+"si").ToArray() ?? [];
        var known = new Dictionary<int,string>();
        var source = sheet.Element(ns+"sheetData")?.Elements(ns+"row").Skip(rowsPage*MaxRows).Take(MaxRows+1).ToArray() ?? [];
        if (source.Length==0) return false;
        var rows = new List<string[]>();
        var width = 1;
        foreach (var row in source.Take(MaxRows))
        {
            var cells = new string[MaxColumns+1];
            cells[0] = (string?)row.Attribute("r") ?? (rowsPage*MaxRows+rows.Count+1).ToString();
            var next = 1;
            foreach (var cell in row.Elements(ns+"c"))
            {
                var column = Column((string?)cell.Attribute("r"),next);
                if (column>MaxColumns) { output.Truncated = true; continue; }
                next = column+1;
                var value = cell.Element(ns+"v")?.Value ?? "";
                cells[column] = (string?)cell.Attribute("t") switch
                {
                    "inlineStr" => RichText(cell.Element(ns+"is"),output),
                    "s" => SharedValue(value),
                    "b" => value switch { "1"=>"TRUE","0"=>"FALSE",_=>value },
                    _ => value
                };
                width = Math.Max(width,column);
            }
            rows.Add(cells);
        }
        var headings = new[] {""}.Concat(Enumerable.Range('A',width).Select(letter=>((char)letter).ToString()));
        output.Table(new[] {headings}.Concat(rows.Select(row=>row.Take(width+1).Select(value=>value ?? ""))),true);
        return source.Length>MaxRows;

        string SharedValue(string index)
        {
            if (!int.TryParse(index,out var key) || key<0 || key>=strings.Length) return "";
            if (!known.TryGetValue(key,out var text)) known.Add(key,text=RichText(strings[key],output));
            return text;
        }
    }

    private static int Column(string? reference,int fallback)
    {
        if (string.IsNullOrEmpty(reference)) return fallback;
        var column = 0;
        foreach (var letter in reference)
        {
            if (letter is < 'A' or > 'Z') break;
            column = column*26+letter-'A'+1;
            if (column>MaxColumns) return column;
        }
        return column==0 ? fallback : column;
    }

    private static string RichText(XElement? node,Content output)
    {
        if (node is null) return "";
        var ns = node.Name.Namespace;
        return output.Prefix(node.Elements().Where(child=>child.Name==ns+"t" || child.Name==ns+"r")
            .Select(child=>child.Name==ns+"t" ? child.Value : child.Element(ns+"t")?.Value ?? ""),500);
    }

    private static async Task SlideBlocks(XElement slide,Content output,Package package,string path)
    {
        var drawing = slide.Name.Namespace==Slide ? Drawing : (XNamespace)(Strict+"drawingml/main");
        var shapes = slide.Element(slide.Name.Namespace+"cSld")?.Element(slide.Name.Namespace+"spTree");
        if (shapes is null) return;
        foreach (var item in shapes.Descendants().Where(node=>node.Name==drawing+"p" || node.Name==drawing+"tbl" || node.Name==slide.Name.Namespace+"pic"))
        {
            if (output.Full) { output.Truncated = true; return; }
            if (item.Name==slide.Name.Namespace+"pic") await package.Images(item,path,output);
            else if (item.Name==drawing+"tbl")
                output.Table(item.Elements(drawing+"tr").Select(row=>row.Elements(drawing+"tc").Select(cell=>
                    CellText(cell.Descendants(drawing+"p"),drawing,output))));
            else if (!item.Ancestors(drawing+"tbl").Any())
            {
                var shape=item.Ancestors(slide.Name.Namespace+"sp").FirstOrDefault();
                var placeholder=(string?)shape?.Element(slide.Name.Namespace+"nvSpPr")?.Element(slide.Name.Namespace+"nvPr")
                    ?.Element(slide.Name.Namespace+"ph")?.Attribute("type");
                output.Text(Paragraph(item,drawing,output,6000),placeholder is "title" or "ctrTitle");
            }
        }
    }

    private sealed class Content
    {
        public readonly List<Block> Blocks = [];
        private int remaining = 48_000;
        public int ImageBytes { get; set; }
        public int Images { get; set; }
        public bool Full => remaining<=0 || Blocks.Count>=150;
        public bool Truncated { get; set; }

        public string Label(string text) => Limit(text,100);

        public string Prefix(IEnumerable<string> parts,int maximum)
        {
            var text = new StringBuilder();
            foreach (var part in parts)
            {
                var room = maximum-text.Length;
                if (part.Length<=room) { text.Append(part); continue; }
                if (room>0 && char.IsHighSurrogate(part[room-1])) room--;
                text.Append(part.AsSpan(0,room));
                Truncated = true;
                break;
            }
            return text.ToString();
        }

        private string Limit(string text,int maximum)
        {
            var limit = Math.Min(remaining,maximum);
            if (text.Length>limit)
            {
                Truncated = true;
                if (limit>0 && char.IsHighSurrogate(text[limit-1])) limit--;
                text = text[..limit];
            }
            remaining -= text.Length;
            return text;
        }

        public void Text(string text,bool heading = false)
        {
            if (!string.IsNullOrWhiteSpace(text)) Blocks.Add(new(heading ? "heading" : "text",Limit(text,6000)));
        }

        public void WordText(XElement paragraph,bool heading)
        {
            var ns=paragraph.Name.Namespace;
            var runs=new List<TextRun>();
            var room=Math.Min(remaining,6000);
            foreach(var run in paragraph.Descendants(ns+"r").Where(run=>!run.Ancestors(ns+"del").Any()))
            {
                if(room<=0 || runs.Count>=400) { Truncated=true;break; }
                var text=Paragraph(run,ns,this,room,true);
                if(text.Length==0)continue;
                room-=text.Length;
                var props=run.Element(ns+"rPr");
                bool Enabled(string name) => props?.Element(ns+name) is { } style &&
                    (string?)style.Attribute(ns+"val") is not ("0" or "false" or "off" or "none");
                runs.Add(new(text,Enabled("b"),Enabled("i"),Enabled("u")));
            }
            if(runs.Count==0)return;
            var value=Limit(string.Concat(runs.Select(run=>run.Text)),6000);
            Blocks.Add(new(heading ? "heading" : "text",value,Runs:runs.Any(run=>run.Bold || run.Italic || run.Underline) ? runs.ToArray() : null));
        }

        public void Table(IEnumerable<IEnumerable<string>> input,bool headings = false)
        {
            var rows = new List<string[]>();
            foreach (var row in input.Take(MaxRows+2))
            {
                if (Full || rows.Count>=MaxRows+(headings ? 1 : 0)) { Truncated = true; break; }
                var cells = row.Take(MaxColumns+2).ToArray();
                var width = MaxColumns+(headings ? 1 : 0);
                if (cells.Length>width) Truncated = true;
                rows.Add(cells.Take(width).Select(cell=>Limit(cell,500)).ToArray());
            }
            if (rows.Count!=0) Blocks.Add(new(headings ? "grid" : "table",Rows:rows.ToArray()));
        }
    }

    private sealed class Package(ZipArchive zip,CancellationToken cancel)
    {
        public const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        public const string StrictRelationships = Strict+"officeDocument/relationships";
        private readonly Dictionary<string,Dictionary<string,Link>> linkCache = [];

        public async Task Images(XElement node,string part,Content output)
        {
            var refs = node.Descendants().Where(child=>child.Name==Drawing+"blip" || child.Name==XName.Get("blip",Strict+"drawingml/main"))
                .Select(child=>(string?)child.Attribute(XName.Get("embed",Relationships)) ?? (string?)child.Attribute(XName.Get("embed",StrictRelationships)))
                .Where(id=>id is not null).Take(20).ToArray();
            if (refs.Length==0) return;
            var links=await Links(part);
            foreach(var id in refs)
            {
                if(output.Images>=12 || output.Full) { output.Truncated=true; return; }
                if(!links.TryGetValue(id!,out var image) || image.Type!="image" ||
                    zip.GetEntry(image.Path) is not {Length: >8 and <=2*1024*1024} entry) continue;
                if(output.ImageBytes+entry.Length>4*1024*1024) { output.Truncated=true; continue; }
                var bytes=new byte[(int)entry.Length];
                await using(var stream=entry.Open()) await stream.ReadExactlyAsync(bytes,cancel);
                var mime=bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) ? "image/png" :
                    bytes[0]==255 && bytes[1]==216 && bytes[2]==255 ? "image/jpeg" : null;
                if(mime is null) continue;
                using var buffer=new MemoryStream(bytes,false);
                try
                {
                    using var original=Image.FromStream(buffer,false,false);
                    if(original.Width<=0 || original.Height<=0 || (long)original.Width*original.Height>16_000_000) continue;
                    var fit=Math.Min(1d,1024d/Math.Max(original.Width,original.Height));
                    using var safe=new Bitmap(original,Math.Max(1,(int)(original.Width*fit)),Math.Max(1,(int)(original.Height*fit)));
                    using var encoded=new MemoryStream();
                    safe.Save(encoded,System.Drawing.Imaging.ImageFormat.Png);
                    if(output.ImageBytes+encoded.Length>4*1024*1024) { output.Truncated=true; continue; }
                    output.Blocks.Add(new("image",Image:Convert.ToBase64String(encoded.GetBuffer(),0,(int)encoded.Length)));
                    output.ImageBytes+=(int)encoded.Length;
                    output.Images++;
                }
                catch(Exception error) when(error is ArgumentException or System.Runtime.InteropServices.ExternalException) { }
            }
        }

        public async Task<XElement?> Part(string path)
        {
            if (zip.GetEntry(path) is not { Length: >0 and <=MaxPart } entry) return null;
            var settings = new XmlReaderSettings
            {
                Async=true,DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaxPart
            };
            await using (var probe = entry.Open())
            using (var scan = XmlReader.Create(probe,settings))
            {
                var elements = 0;
                while (await scan.ReadAsync())
                {
                    cancel.ThrowIfCancellationRequested();
                    if (scan.Depth>64 || scan.NodeType==XmlNodeType.Element && ++elements>120_000) return null;
                }
            }
            await using var file = entry.Open();
            using var reader = XmlReader.Create(file,settings);
            return (await XDocument.LoadAsync(reader,LoadOptions.PreserveWhitespace,cancel)).Root;
        }

        public async Task<Dictionary<string,Link>> Links(string path)
        {
            if (linkCache.TryGetValue(path,out var cached)) return cached;
            var slash = path.LastIndexOf('/')+1;
            var directory = path[..slash];
            var name = path[slash..];
            var root = await Part(directory+"_rels/"+name+".rels");
            var result = new Dictionary<string,Link>(StringComparer.Ordinal);
            linkCache[path]=result;
            if (root is null || root.Name.LocalName!="Relationships") return result;
            foreach (var link in root.Elements(root.Name.Namespace+"Relationship"))
            {
                if ((string?)link.Attribute("TargetMode") is { } mode && mode!="Internal") continue;
                var type = (string?)link.Attribute("Type") ?? "";
                if (!type.StartsWith(Relationships+"/",StringComparison.Ordinal) &&
                    !type.StartsWith(StrictRelationships+"/",StringComparison.Ordinal)) continue;
                var id = (string?)link.Attribute("Id");
                var target = LocalPath(directory,(string?)link.Attribute("Target"));
                if (id is not null && target is not null) result.TryAdd(id,new(type[(type.LastIndexOf('/')+1)..],target));
            }
            return result;
        }

        private static string? LocalPath(string directory,string? target)
        {
            if (string.IsNullOrEmpty(target) || target.IndexOfAny(['\\',':','?','#'])>=0 || target.StartsWith("//",StringComparison.Ordinal)) return null;
            var origin = new Uri("https://package.invalid/"+directory);
            if (!Uri.TryCreate(origin,target,out var resolved) || resolved.Authority!=origin.Authority) return null;
            var name = Uri.UnescapeDataString(resolved.AbsolutePath.TrimStart('/'));
            return name.IndexOfAny(['\\',':','?','#','\0'])<0 && !name.Split('/').Any(part=>part is "" or "." or "..") ? name : null;
        }
    }
}
