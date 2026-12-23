using System.IO.Compression;
using System.Text.Json;

namespace Alexish.Archive;

internal sealed partial class ExportPackage
{
    private static bool GrokBackend(ZipArchiveEntry entry)=>entry.Name=="prod-grok-backend.json";

    private void SelectGrok(ZipArchive archive)
    {
        // Never publish the account, sessions, key or billing sidecars.
        var backend=archive.Entries.Single(GrokBackend);
        var path=backend.FullName.Split('/');
        if(path.Length!=5||path[0]!="ttl"||path[1]!="30d"||path[2]!="export_data"||
            !Guid.TryParseExact(path[3],"D",out _))throw Invalid();
        var prefix=backend.FullName[..^backend.Name.Length]+"prod-mc-asset-server/";
        selected.Add(backend);
        foreach(var entry in archive.Entries)
        {
            if(!entry.FullName.StartsWith(prefix,StringComparison.Ordinal)||entry.Name!="content")continue;
            var parts=entry.FullName.Split('/');
            if(!(parts.Length==7||parts.Length==8&&parts[5]=="")||!Guid.TryParseExact(parts[^2],"D",out _))throw Invalid();
            selected.Add(entry);
        }
    }

    internal List<JsonElement> ExportProjects {get;}=[];
    private void ReadGrok(JsonElement root,ZipArchiveEntry backend,CancellationToken cancel)
    {
        var owner=backend.FullName.Split('/')[3];
        Account(owner);
        if(root.TryGetProperty("projects",out var projects)&&projects.ValueKind==JsonValueKind.Array)
            foreach(var project in projects.EnumerateArray())
                if(Field(project,"user_id")==owner && Field(project,"workspace_id") is {Length:>0 and <=256} projectId &&
                    Field(project,"name") is {Length:>0} name)
                    ExportProjects.Add(JsonSerializer.SerializeToElement(new{uuid=projectId,name,
                        prompt_template=Field(project,"custom_personality")??"",created_at=Field(project,"create_time")}));
        var assets=selected.Where(e=>!GrokBackend(e)).ToDictionary(e=>e.FullName.Split('/')[^2]);
        var ids=new HashSet<string>();
        foreach(var item in root.GetProperty("conversations").EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            var raw=item.GetProperty("conversation");
            var id=Field(raw,"id");
            if(string.IsNullOrWhiteSpace(id)||!ids.Add(id)||Field(raw,"user_id")!=owner)throw Invalid();
            var chat=new IncomingChat("Grok","",id,Field(raw,"title")??"Без названия",null,null,[],
                CreatedAt:ExportNormalizer.Time(raw,"create_time"),UpdatedAt:ExportNormalizer.Time(raw,"modify_time"));
            foreach(var pair in item.GetProperty("responses").EnumerateArray())
            {
                var m=pair.GetProperty("response");
                var mid=Field(m,"_id");
                if(Field(m,"conversation_id")!=id||string.IsNullOrWhiteSpace(mid))throw Invalid();
                var sender=Field(m,"sender")??throw Invalid();
                var role=sender.ToLowerInvariant() switch
                {
                    "human"=>"user",
                    "assistant"=>"assistant",
                    var name when name.StartsWith("grok-",StringComparison.Ordinal)=>"assistant",
                    _=>sender
                };
                var date=m.GetProperty("create_time").GetProperty("$date");
                if(!long.TryParse(Field(date,"$numberLong"),out var milliseconds))throw Invalid();
                var time=DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
                var refs=new List<IncomingAttachment>();
                if(m.TryGetProperty("file_attachments",out var files)&&files.ValueKind==JsonValueKind.Array)
                    foreach(var file in files.EnumerateArray())
                    {
                        var key=file.GetString()??throw Invalid();
                        if(!Guid.TryParseExact(key,"D",out _))throw Invalid();
                        if(refs.Any(a=>a.Id==key))continue;
                        var attachment=new IncomingAttachment(key,key,"application/octet-stream",file);
                        refs.Add(attachment);
                        if(assets.TryGetValue(key,out var entry))Linked[attachment]=entry;
                    }
                chat.Messages.Add(new(mid,role,Field(m,"message")??"",m,Field(m,"parent_response_id"),time,refs));
            }
            if(chat.Messages.Count>10000)throw Invalid();
            var model=chat.Messages.Where(m=>m.Role=="assistant" && m.Raw.HasValue)
                .OrderByDescending(m=>m.Time).Select(m=>Field(m.Raw!.Value,"model"))
                .FirstOrDefault(name=>!string.IsNullOrWhiteSpace(name) && name.Length<=500);
            Normalized.Add((chat with{Model=model},ExportNormalizer.Time(raw,"modify_time")));
        }
    }
}
