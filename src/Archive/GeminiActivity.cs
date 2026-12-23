using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Alexish.Archive;

internal sealed partial class ExportPackage
{
    private sealed record Turn(string Chat,DateTimeOffset? Time,string Prompt,string Response,JsonElement User,
        JsonElement Reply,List<IncomingAttachment> Files);

    private static readonly Regex Conversation=new(@"^https://gemini\.google\.com/app/([a-fA-F0-9]{16})$",RegexOptions.NonBacktracking);
    private static readonly Regex ActivityDate=new(@"^(\d{1,2}) ([а-яё]+)\.? (\d{4}) г\., (\d{2}:\d{2}:\d{2}) ([A-Z]+)$",RegexOptions.NonBacktracking);
    private static DateTimeOffset? ParseDate(Match m)
    {
        var month=m.Groups[2].Value switch
        {
            "янв"=>1,"февр" or "фев"=>2,"мар" or "марта"=>3,"апр"=>4,"мая"=>5,"июн" or "июня"=>6,
            "июл" or "июля"=>7,"авг"=>8,"сен" or "сент"=>9,"окт"=>10,"ноя" or "нояб"=>11,"дек"=>12,_=>0
        };
        // Use the explicitly printed offset. Do not infer the zone from the PC.
        var offset=m.Groups[5].Value switch{"CET"=>"+01:00","CEST"=>"+02:00","UTC" or "GMT"=>"+00:00",_=>null};
        if(offset==null||month==0)return null;
        var stamp=$"{m.Groups[3].Value}-{month:00}-{m.Groups[1].Value.PadLeft(2,'0')}T{m.Groups[4].Value}{offset}";
        return DateTimeOffset.TryParseExact(stamp,"yyyy-MM-dd'T'HH:mm:sszzz",CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal,out var at)?at:null;
    }

    private void ReadGemini(string html,CancellationToken cancel)
    {
        // Only the constrained, non-executable Takeout activity body. No browser,
        // external entities, styles, remote resources or JavaScript.
        var begin=html.IndexOf("<body",StringComparison.Ordinal);
        var end=html.LastIndexOf("</body>",StringComparison.Ordinal);
        if(begin<0||end<=begin)throw Invalid();
        var body=html[begin..(end+7)].Replace("&nbsp;","&#160;").Replace("&emsp;","&#8195;")
            .Replace("\u001b","&#27;");
        body=Regex.Replace(body,@"<(br|hr|img)\b([^<>]*)>",m=>m.Groups[2].Value.EndsWith('/')?m.Value:m.Value[..^1]+"/>",
            RegexOptions.NonBacktracking);
        var options=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,CheckCharacters=false};
        using var reader=XmlReader.Create(new StringReader(body),options);
        XElement root;
        try{root=XElement.Load(reader,LoadOptions.PreserveWhitespace);}
        catch(XmlException){throw Invalid();}
        var files=selected.Where(e=>!Html(e)).ToDictionary(e=>e.Name,StringComparer.OrdinalIgnoreCase);
        var turns=new List<Turn>();
        var candidates=new Dictionary<IncomingAttachment,ZipArchiveEntry>();
        static bool Has(XElement node,string key)=>node.Name=="div"&&
            ((string?)node.Attribute("class")??"").Split(' ').Contains(key);
        foreach(var cell in root.Descendants("div").Where(x=>Has(x,"outer-cell")))
        {
            cancel.ThrowIfCancellationRequested();
            var header=cell.Descendants("div").SingleOrDefault(x=>Has(x,"header-cell"));
            if(header?.Value.Trim()!="Приложения Gemini")throw Invalid();
            var columns=cell.Descendants("div").Where(x=>Has(x,"content-cell")).ToArray();
            if(columns.Length!=3||!Has(columns[2],"mdl-typography--caption"))throw Invalid();
            var caption=columns[2];
            var ids=caption.Descendants("a").Select(a=>Conversation.Match((string?)a.Attribute("href")??""))
                .Where(m=>m.Success).Select(m=>m.Value).Distinct().ToArray();
            var nodes=columns[0].Nodes().ToList();
            var first=nodes.FindIndex(n=>n is XElement e&&e.Name=="br");
            var title=Plain(nodes.Take(Math.Max(0,first)));
            const string label="Отправлен запрос\u00a0";
            if(!title.StartsWith(label,StringComparison.Ordinal))
            {
                if(ids.Length!=0)throw Invalid();
                continue; // Feedback and other non-chat actions stay in the scoped original.
            }
            if(cell.Descendants().Any(n=>n.Ancestors().Take(80).Count()>=80||n.Name.LocalName is "script" or "iframe" or "object"))
                throw Invalid();
            var prompt=title[label.Length..];
            var dates=nodes.Select((n,i)=>(n,i)).Where(x=>x.n is XText)
                .Select(x=>(Match:ActivityDate.Match(((XText)x.n).Value.Replace('\u00a0',' ').Replace('\u202f',' ').Trim()),x.i))
                .Where(x=>x.Match.Success).ToList();
            if(dates.Count!=1||ids.Length!=1||ParseDate(dates[0].Match) is not {} time)
            {
                Uncertain.Add(Ids.Hash(cell.Value));continue;
            }
            var split=dates[0].i;
            var details=nodes.Skip(first+1).Take(split-first-1).ToList();
            var markup=nodes.Skip(split+1).ToList();
            var reply=Markdown(markup).Trim();
            var refs=new Dictionary<string,IncomingAttachment>(StringComparer.OrdinalIgnoreCase);
            var anchors=details.OfType<XElement>().SelectMany(e=>e.DescendantsAndSelf("a"))
                .Select(a=>(string?)a.Attribute("href"));
            var images=columns[1].Descendants("img").Select(i=>(string?)i.Attribute("src"));
            foreach(var link in anchors.Concat(images))
            {
                if(string.IsNullOrEmpty(link)||Uri.TryCreate(link,UriKind.Absolute,out _))continue;
                var name=Uri.UnescapeDataString(link);
                if(name is "." or ".."||name.IndexOfAny(['/','\\',':','\0'])>=0)throw Invalid();
                if(!files.TryGetValue(name,out var entry)&&name.EndsWith(".md",StringComparison.OrdinalIgnoreCase))
                    files.TryGetValue(name[..^3],out entry);
                var key="takeout:"+Ids.Hash(entry?.Name??name);
                var file=new IncomingAttachment(key,name,Media(name),JsonSerializer.SerializeToElement(new{href=link,entry=entry?.Name}));
                if(refs.TryAdd(key,file)&&entry!=null)candidates[file]=entry;
            }
            var user=JsonSerializer.SerializeToElement(new{activity=dates[0].Match.Value,prompt,
                details=Plain(details),links=refs.Values.Select(f=>f.Raw),url=ids[0]});
            var response=JsonSerializer.SerializeToElement(new{activity=dates[0].Match.Value,format="takeout",text=reply});
            turns.Add(new(ids[0],time,prompt,reply,user,response,refs.Values.ToList()));
        }
        foreach(var group in turns.GroupBy(t=>t.Chat))
        {
            var id="takeout:"+group.Key[(group.Key.LastIndexOf('/')+1)..];
            var chat=new IncomingChat("Gemini","",id,"Без названия",group.Key,null,[],
                CreatedAt:group.Min(t=>t.Time),UpdatedAt:group.Max(t=>t.Time));
            foreach(var cluster in group.OrderBy(t=>t.Time).GroupBy(t=>t.Time))
            {
                var key="activity:"+cluster.Key!.Value.UtcTicks.ToString(CultureInfo.InvariantCulture);
                if(cluster.Count()!=1){Uncertain.Add(id+":"+key);continue;}
                var turn=cluster.Single();
                foreach(var file in turn.Files)
                    if(candidates.TryGetValue(file,out var entry))Linked[file]=entry;
                chat.Messages.Add(new(key+":user","user",turn.Prompt,turn.User,null,turn.Time,turn.Files));
                if(turn.Response.Length>0)
                    chat.Messages.Add(new(key+":assistant","assistant",turn.Response,turn.Reply,key+":user",turn.Time));
            }
            if(chat.Messages.Count>10000)throw Invalid();
            if(chat.Messages.Count>0)
            {
                var title=ActivityTitle(chat.Messages.First().Text);
                Normalized.Add((chat with{Title=title},null));
            }
            static string ActivityTitle(string prompt)
            {
                var text=Regex.Replace(prompt.Trim(),@"\s+"," ");
                return text.Length==0?"Gemini":text.Length>100?text[..(char.IsHighSurrogate(text[95])?95:96)]+"…":text;
            }
        }
    }

    private static string Plain(IEnumerable<XNode> nodes)=>string.Concat(nodes.Select(n=>n is XText t?t.Value:n is XElement e?e.Value:""));

    // Convert structural markup to the viewer's Markdown subset. Raw HTML is
    // retained only inside the private original ZIP and never rendered directly.
    private static string Markdown(IEnumerable<XNode> nodes)
    {
        static string Fence(string s)=>new('`',Math.Max(3,Regex.Matches(s,"`+").Select(m=>m.Length+1).DefaultIfEmpty().Max()));
        static string Render(XNode node)
        {
            if(node is XText t)return t.Value;
            if(node is not XElement e)return "";
            var tag=e.Name.LocalName;
            if(tag=="pre")
            {
                var fence=Fence(e.Value);
                return "\n\n"+fence+"\n"+e.Value.TrimEnd('\n')+"\n"+fence+"\n\n";
            }
            if(tag=="code")
            {
                var q=e.Value.Contains('`')?Fence(e.Value):"`";
                return q+e.Value+q;
            }
            if(tag=="table")
            {
                var rows=e.Descendants("tr").Select(r=>r.Elements().Where(c=>c.Name=="th"||c.Name=="td")
                    .Select(c=>Markdown(c.Nodes()).Trim().Replace("\n"," ").Replace("|","\\|")).ToList()).ToList();
                if(rows.Count==0)return "";
                var width=rows.Max(r=>r.Count);
                var lines=rows.Select(r=>"| "+string.Join(" | ",r.Concat(Enumerable.Repeat("",width-r.Count)))+" |").ToList();
                lines.Insert(1,"|"+string.Concat(Enumerable.Repeat("---|",width)));
                return "\n\n"+string.Join("\n",lines)+"\n\n";
            }
            if(tag is "ul" or "ol")
                return "\n"+string.Join("\n",e.Elements("li").Select((li,i)=>(tag=="ul"?"- ":(i+1)+". ")+
                    Markdown(li.Nodes()).Trim().Replace("\n","\n  ")))+"\n\n";
            var s=Markdown(e.Nodes());
            if(tag=="a"&&Uri.TryCreate((string?)e.Attribute("href"),UriKind.Absolute,out var url)&&url.Scheme is "http" or "https")
                return "["+s.Replace("]","\\]")+"](<"+url.AbsoluteUri+">)";
            return tag switch
            {
                "p"=>s+"\n\n","br"=>"\n","hr"=>"\n\n---\n\n",
                "b" or "strong"=>"**"+s+"**","em" or "i"=>"*"+s+"*",
                "h1" or "h2" or "h3" or "h4" or "h5" or "h6"=>"\n"+new string('#',tag[1]-'0')+" "+s+"\n\n",
                "blockquote"=>"> "+s.Trim().Replace("\n","\n> ")+"\n\n",_=>s
            };
        }
        return string.Concat(nodes.Select(Render));
    }
}
