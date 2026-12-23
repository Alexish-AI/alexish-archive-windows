using System.Text.Json;
using System.Text.RegularExpressions;

namespace Alexish.Archive;

public static class ExportNormalizer
{
    public static string? String(JsonElement v,string key)=>v.ValueKind==JsonValueKind.Object&&v.TryGetProperty(key,out var item)&&item.ValueKind==JsonValueKind.String?item.GetString():null;
    internal static DateTimeOffset? Time(JsonElement v,string key){if(v.ValueKind!=JsonValueKind.Object||!v.TryGetProperty(key,out var t))return null;if(t.ValueKind==JsonValueKind.Number&&t.TryGetDouble(out var seconds))return DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds*1000));return t.ValueKind==JsonValueKind.String&&DateTimeOffset.TryParse(t.GetString(),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal|System.Globalization.DateTimeStyles.AdjustToUniversal,out var date)?date:null;}
    // The export's own stated date, never the archive receipt or file mtime.
    public static DateTimeOffset? Exported(JsonElement v)=>Time(v,"exported_at")??Time(v,"export_date")??Time(v,"export_time")??Time(v,"exportedAt")??Time(v,"exportDate");
    // The object's own source dates. Missing or malformed fields stay null.
    public static (DateTimeOffset? Created,DateTimeOffset? Updated,DateTimeOffset? Exported) Dates(JsonElement v)=>(
        Time(v,"created_at")??Time(v,"create_time")??Time(v,"createdAt")??Time(v,"inserted_at"),
        Time(v,"updated_at")??Time(v,"update_time")??Time(v,"updatedAt"),
        Exported(v));
    public static IncomingChat Chat(string source,string account,JsonElement value)
    {
        if(source=="Archive")return value.Deserialize<IncomingChat>(Settings.Json)??throw new InvalidDataException();
        var messages=new List<IncomingMessage>();var id=String(value,"conversation_id")??String(value,"uuid")??String(value,"id")??throw new InvalidDataException("У беседы нет ID");
        if(source=="ChatGPT"&&value.TryGetProperty("mapping",out var mapping))
        {
            var parents=mapping.EnumerateObject().ToDictionary(n=>n.Name,n=>
                n.Value.TryGetProperty("message",out var msg)?String(msg,"id")??n.Name:n.Name);
            foreach(var node in mapping.EnumerateObject())
            {
                if(!node.Value.TryGetProperty("message",out var m)||m.ValueKind!=JsonValueKind.Object)continue;
                var role=m.TryGetProperty("author",out var a)?String(a,"role")??"unknown":"unknown";var text=m.TryGetProperty("content",out var content)?Text(content):"";
                messages.Add(new(String(m,"id")??node.Name,role,text,m.Clone(),String(node.Value,"parent") is {} parent?parents.GetValueOrDefault(parent,parent):null,Time(m,"create_time")??Time(m,"created_at"),References(m),Time(m,"updated_time")??Time(m,"update_time")??Time(m,"updated_at"),Exported(value)));
            }
        }
        else if(source=="Claude"&&value.TryGetProperty("chat_messages",out var list))
        {
            foreach(var m in list.EnumerateArray()){var text=String(m,"text");if(string.IsNullOrEmpty(text)&&m.TryGetProperty("content",out var c))text=Text(c);messages.Add(new(String(m,"uuid")??String(m,"id")??"",String(m,"sender")=="human"?"user":String(m,"sender")??"unknown",text??"",m.Clone(),String(m,"parent_message_uuid"),Time(m,"created_at")??Time(m,"create_time"),References(m),Time(m,"updated_at")??Time(m,"update_time")??Time(m,"updated_time"),Exported(value)));}
        }
        else throw new InvalidDataException("Формат беседы "+source+" не распознан");
        var project=source switch
        {
            "ChatGPT" when String(value,"project_id") is {Length:>0} projectValue=>projectValue,
            "ChatGPT" when String(value,"gizmo_id") is { } gizmo&&gizmo.StartsWith("g-p-",StringComparison.Ordinal)=>gizmo,
            "Claude" => String(value,"project_id")??String(value,"project_uuid"),
            _=>null
        };
        var projectName=String(value,"project_name")??String(value,"gizmo_name");
        if(string.IsNullOrWhiteSpace(project)&&value.TryGetProperty("project",out var nested)&&nested.ValueKind==JsonValueKind.Object)
        {
            project=String(nested,"id")??String(nested,"uuid");
            projectName=String(nested,"name")??projectName;
        }
        return new(source,account,id,String(value,"title")??String(value,"name")??"Без названия",source=="ChatGPT"?"https://chatgpt.com/c/"+id:source=="Claude"?"https://claude.ai/chat/"+id:null,String(value,"default_model_slug")??String(value,"model")??
            messages.Where(m=>m.Role=="assistant").OrderByDescending(m=>m.Time)
                .Select(m=>m.Raw is {} data && data.TryGetProperty("metadata",out var md)?String(md,"model_slug"):null)
                .FirstOrDefault(name=>!string.IsNullOrWhiteSpace(name)&&name.Length<=500),messages,
            CreatedAt:Time(value,"create_time")??Time(value,"created_at")??Time(value,"createdAt"),ProjectId:project,ProjectName:projectName,
            // Only the conversation's own update field. A last-message date is
            // the date of a different object and is never a chat's own date.
            UpdatedAt:Time(value,"update_time")??Time(value,"updated_at")??Time(value,"updatedAt"),ExportedAt:Exported(value));
    }
    public static string Text(JsonElement v)
    {
        if(v.ValueKind==JsonValueKind.String)return v.GetString()!;
        if(v.ValueKind==JsonValueKind.Array)return string.Join("\n",v.EnumerateArray().Select(Text).Where(t=>t.Length>0));
        if(v.ValueKind!=JsonValueKind.Object)return "";
        if(String(v,"type") is "thinking" or "redacted_thinking")return "";
        foreach(var key in new[]{"text","parts","content","output","result","thoughts"})if(v.TryGetProperty(key,out var text)){var result=Text(text);if(result.Length>0)return result;}
        return "";
    }
    public static List<IncomingAttachment> References(JsonElement message)
    {
        var refs=new Dictionary<string,IncomingAttachment>();
        void Add(string id,JsonElement raw){var name=String(raw,"file_name")??String(raw,"filename")??String(raw,"name")??id;var dates=Dates(raw);refs.TryAdd(id,new(id,name,String(raw,"mime_type")??String(raw,"file_type")??String(raw,"content_type")??"application/octet-stream",raw.Clone(),dates.Created,dates.Updated,dates.Exported));}
        void Walk(JsonElement v,string key="",int depth=0)
        {
            if(depth>40)return;
            if(v.ValueKind==JsonValueKind.Array){foreach(var i in v.EnumerateArray())Walk(i,key,depth+1);return;}
            if(v.ValueKind==JsonValueKind.Object)
            {
                if(key is "attachments" or "files" or "fileAttachmentsMetadata"){var id=String(v,"file_id")??String(v,"uuid")??String(v,"id")??String(v,"fileUuid")??String(v,"file_uuid");if(id is not null)Add(id,v);else if(String(v,"file_name") is not null||String(v,"filename") is not null)Add("opaque:"+Ids.Hash(ImportIdentity.Canonical(v)),v);}
                var pointer=String(v,"asset_pointer");if(pointer is not null){var match=Regex.Match(pointer,@"^(?:file-service|sediment)://([^/]+)");if(match.Success)Add(match.Groups[1].Value,v);}
                if(InlineAsset(v) is { } inline)Add("inline:"+Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(inline.Bytes)),v);
                var fid=String(v,"file_id");if(fid is not null&&Regex.IsMatch(fid,@"^file[-_]"))Add(fid,v);
                foreach(var field in v.EnumerateObject())Walk(field.Value,field.Name,depth+1);
            }
        }
        Walk(message);
        // Claude can describe one attachment twice. Pair by name only when both
        // lists are unambiguous in this message. Preserve the text as a derivative.
        if(message.ValueKind==JsonValueKind.Object && message.TryGetProperty("files",out var files)&&files.ValueKind==JsonValueKind.Array &&
           message.TryGetProperty("attachments",out var descriptors)&&descriptors.ValueKind==JsonValueKind.Array)
        {
            var byName=files.EnumerateArray().Where(x=>String(x,"file_uuid")!=null).ToLookup(x=>String(x,"file_name"));
            foreach(var group in descriptors.EnumerateArray().GroupBy(x=>String(x,"file_name")))
            {
                if(string.IsNullOrWhiteSpace(group.Key)||group.Count()!=1||byName[group.Key].Count()!=1)continue;
                var file=byName[group.Key].Single();
                var descriptor=group.Single();
                if(String(descriptor,"extracted_content")==null)continue;
                var opaque="opaque:"+Ids.Hash(ImportIdentity.Canonical(descriptor));
                if(!refs.TryGetValue(opaque,out var matched))continue;
                var id=String(file,"file_uuid")!;
                if(string.IsNullOrWhiteSpace(id)||!refs.ContainsKey(id))continue;
                refs.Remove(opaque);
                refs[id]=matched with{Id=id};
            }
        }
        return refs.Values.ToList();
    }
    public static string ProfileText(JsonElement value)=>value.ValueKind==JsonValueKind.String?value.GetString()!:String(value,"content")??String(value,"text")??String(value,"memory")??String(value,"prompt_template")??ImportIdentity.Canonical(value);
    public static (string Mime,byte[] Bytes)? InlineAsset(JsonElement value)
    {
        var url=String(value,"image_url");if(url is null&&value.ValueKind==JsonValueKind.Object&&value.TryGetProperty("image_url",out var image))url=String(image,"url");
        if(url?.StartsWith("data:",StringComparison.Ordinal)==true){var comma=url.IndexOf(',');if(comma>5&&url[..comma].EndsWith(";base64",StringComparison.Ordinal)){var bytes=Convert.FromBase64String(url[(comma+1)..]);if(bytes.Length>128L*1024*1024)throw new InvalidDataException("Встроенный файл слишком большой");return(url[5..(comma-7)],bytes);}}
        if(value.ValueKind==JsonValueKind.Object&&value.TryGetProperty("source",out var source)&&String(source,"type")=="base64"&&String(source,"data") is string data){var bytes=Convert.FromBase64String(data);if(bytes.Length>128L*1024*1024)throw new InvalidDataException("Встроенный файл слишком большой");return(String(source,"media_type")??"application/octet-stream",bytes);}
        return null;
    }
    public static IEnumerable<(string Path,string Text,JsonElement Raw,bool Stable)> Instructions(
        JsonElement value,string path="",bool stable=true)
    {
        if(value.ValueKind==JsonValueKind.Object)
        {
            foreach(var field in value.EnumerateObject())
            {
                var p=path+"/"+field.Name.Replace("~","~0").Replace("/","~1").Replace("@","~2");
                if(field.Value.ValueKind==JsonValueKind.String &&
                    (field.Name.Contains("instruction",StringComparison.OrdinalIgnoreCase) ||
                    field.Name is "about_user" or "about_model" or "model_editable_context"))
                    yield return(p,field.Value.GetString()!,field.Value.Clone(),stable);
                else foreach(var result in Instructions(field.Value,p,stable))yield return result;
            }
        }
        else if(value.ValueKind==JsonValueKind.Array)
        {
            foreach(var group in value.EnumerateArray().GroupBy(item=>String(item,"uuid")??String(item,"id")))
            {
                var keyed=!string.IsNullOrWhiteSpace(group.Key) && group.Count()==1;
                foreach(var item in group)
                {
                    var p=path+"/@"+Ids.Hash(keyed?group.Key!:ImportIdentity.Canonical(item));
                    foreach(var result in Instructions(item,p,stable&&keyed))yield return result;
                }
            }
        }
    }
}
