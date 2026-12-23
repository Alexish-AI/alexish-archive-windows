using System.Text;
using System.Text.Json;

namespace Alexish.Archive;

public sealed record ImportDecision(string Action, int ExpectedVersion, string? Text = null);

// Stable comparisons ignore JSON object order and whitespace. Arrays retain order.
internal static class ImportIdentity
{
    internal static string Canonical(JsonElement value)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            void Write(JsonElement item)
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    json.WriteStartObject();
                    foreach (var field in item.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
                    {
                        json.WritePropertyName(field.Name);
                        Write(field.Value);
                    }
                    json.WriteEndObject();
                }
                else if (item.ValueKind == JsonValueKind.Array)
                {
                    json.WriteStartArray();
                    foreach (var child in item.EnumerateArray()) Write(child);
                    json.WriteEndArray();
                }
                else if (item.ValueKind == JsonValueKind.Number && item.TryGetDecimal(out var number))
                    json.WriteRawValue(number.ToString("G29", System.Globalization.CultureInfo.InvariantCulture));
                else item.WriteTo(json);
            }
            Write(value);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
    internal static DateTimeOffset? Updated(JsonElement? raw) => raw is { } v
        ? ExportNormalizer.Time(v,"update_time") ?? ExportNormalizer.Time(v,"updated_at") : null;

    internal static string Hash(string text, JsonElement? raw, string? role = null, string? parent = null)
        => Ids.Hash(JsonSerializer.Serialize(new[]{text,role,parent,raw is {} r ? Canonical(r) : "{}"}));
}

// Owner imports only. The caller retains the normal chat/profile row lock and
// commits originals, revisions, refs, index triggers and source evidence together.
internal sealed class ImportMerge(Guid run, ImportService.ImportProgress progress, CancellationToken stop, Func<Task> heartbeat)
{
    internal record Edition(string Kind, Guid Id, string Text, string Hash, DateTimeOffset? At, JsonElement? Raw = null, DateTimeOffset? SourceUpdatedAt = null,
        DateTimeOffset? SourceCreatedAt = null, DateTimeOffset? ExportedAt = null);
    internal static (string Table,string Key,string Edits,string Field) Layout(string kind) => kind switch
    {
        "chat" => ("chats","chat_id","chat_edits","title"),
        "message" => ("messages","message_id","message_edits","text"),
        "profile" => ("profile_records","record_id","profile_edits","text"),
        _ => throw new ArgumentException("Unsupported entity")
    };
    private readonly Dictionary<Guid,string> known = new();
    private readonly List<Guid> confirmed = new();
    // A provider can legitimately revert A -> B -> A. When only the chat is
    // dated, the raw payload of A is identical in both snapshots.
    private static string Evidence(Edition item) => item.Kind=="message" && item.At is {} time
        ? Ids.Hash(item.Hash+time.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)) : item.Hash;
    internal async Task Load(ArchiveStore.Session db,Guid chat)
    {
        known.Clear();confirmed.Clear();
        foreach (var row in await db.RowsCancelable("""
            SELECT jsonb_build_array(m.id,h.fingerprint) FROM archive.messages m
            JOIN archive.import_heads h ON h.entity='message' AND h.object_id=m.id WHERE m.chat_id=$1
            """, stop,chat))
            known.Add(row[0].GetGuid(),row[1].GetString()!);
    }

    internal bool Unchanged(Edition item,DateTimeOffset? chatTime)
    {
        stop.ThrowIfCancellationRequested();
        if (known.GetValueOrDefault(item.Id)!=item.Hash) return false;
        if(chatTime.HasValue && item.At==chatTime)confirmed.Add(item.Id);
        progress.Skipped++;
        return true;
    }

    // An unchanged message seen in a newer snapshot needs only a watermark,
    // never another variant or revision. Group confirmations per transaction.
    internal async Task Confirm(ArchiveStore.Session db,DateTimeOffset? chatTime)
    {
        if(confirmed.Count==0 || chatTime is null)return;
        await db.Exec("""
            WITH advanced AS (
                UPDATE archive.import_heads SET source_at=$2,run_id=$3
                WHERE entity='message' AND object_id=ANY($1) AND (source_at IS NULL OR source_at<$2)
                RETURNING object_id
            )
            UPDATE archive.import_conflicts c SET resolution='superseded',resolved_at=now()
            FROM advanced a WHERE c.entity='message' AND c.object_id=a.object_id
                AND c.resolution IS NULL AND c.source_at<$2
            """,confirmed.ToArray(),chatTime.Value.ToUniversalTime(),run);
    }

    internal async Task Uncertain(ArchiveStore.Session db, string key, string label)
    {
        var id=Ids.Stable("uncertain",key);
        await Conflict(db,new("identity",id,label,Ids.Hash(key),null),"identity","");
    }

    private async Task Conflict(ArchiveStore.Session db, Edition item,string reason,string basis)
    {
        var id=Ids.Stable("import-conflict",item.Kind,item.Id.ToString(),Evidence(item));
        var added=await db.Insert("""
            INSERT INTO archive.import_conflicts(id,entity,object_id,fingerprint,reason,base_text,incoming,source_at,run_id)
            VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9) ON CONFLICT DO NOTHING
            """,id,item.Kind,item.Id,item.Hash,reason,basis,item.Text,item.At?.ToUniversalTime(),run);
        if(added) progress.Conflicts++; else progress.Skipped++;
        if(reason=="identity") progress.Uncertain++;
    }

    internal static async Task<JsonElement> Current(ArchiveStore.Session db,string kind,Guid id)
    {
        var (table,key,edits,field)=Layout(kind);
        var raw=kind=="chat" ? "NULL" : "r.raw";
        var sourceTime=kind=="profile" ? "r.source_time" : "NULL";
        var blocked=kind=="message" ? "(SELECT hidden FROM archive.chats WHERE id=r.chat_id)" :
            "r.archived_at IS NOT NULL OR EXISTS (SELECT FROM archive.import_removals WHERE object_id=r.id AND entity='"+
            (kind=="chat"?"chat":"memory")+"')";
        var rows=await db.Rows($"""
            SELECT jsonb_build_object('original',r.{field},'text',coalesce(e.{field},r.{field}),
                'version',coalesce(e.version,0),'raw',{raw},'archived',{blocked},'source_time',{sourceTime})
            FROM archive.{table} r LEFT JOIN LATERAL (
                SELECT version,{field} FROM archive.{edits} WHERE {key}=r.id ORDER BY version DESC LIMIT 1
            ) e ON true WHERE r.id=$1
            """,id);
        return rows.Single();
    }
    private static async Task SaveHead(ArchiveStore.Session db,Edition item,int managed,Guid job)
    {
        await db.Exec("""
            INSERT INTO archive.import_heads(entity,object_id,fingerprint,source_text,source_at,managed_version,run_id)
            VALUES($1,$2,$3,$4,$5,$6,$7) ON CONFLICT(entity,object_id) DO UPDATE SET
                fingerprint=excluded.fingerprint,source_text=excluded.source_text,source_at=excluded.source_at,
                managed_version=excluded.managed_version,run_id=excluded.run_id
            """,item.Kind,item.Id,item.Hash,item.Text,item.At?.ToUniversalTime(),managed,job);
        if(item.Kind=="chat"&&(item.SourceUpdatedAt??item.At) is { } chatUpdated)
            await db.Exec("UPDATE archive.chats SET source_updated_at=$2::timestamptz,source_created_at=coalesce(source_created_at,$3::timestamptz),exported_at=coalesce(exported_at,$4::timestamptz) WHERE id=$1",item.Id,chatUpdated.ToUniversalTime(),item.SourceCreatedAt?.ToUniversalTime(),item.ExportedAt?.ToUniversalTime());
        if(item.Kind=="profile"&&item.At is not null)
            await db.Exec("UPDATE archive.profile_records SET source_time=greatest(source_time,$2::timestamptz),source_updated_at=greatest(source_updated_at,$3::timestamptz),source_created_at=coalesce(source_created_at,$4::timestamptz),exported_at=coalesce(exported_at,$5::timestamptz) WHERE id=$1",item.Id,item.At.Value.ToUniversalTime(),item.SourceUpdatedAt?.ToUniversalTime(),item.SourceCreatedAt?.ToUniversalTime(),item.ExportedAt?.ToUniversalTime());
        if(item.Kind=="message")
            await db.Exec("UPDATE archive.messages SET source_updated_at=greatest(source_updated_at,$2::timestamptz),source_created_at=coalesce(source_created_at,$3::timestamptz),exported_at=coalesce(exported_at,$4::timestamptz) WHERE id=$1",item.Id,item.SourceUpdatedAt?.ToUniversalTime(),item.SourceCreatedAt?.ToUniversalTime(),item.ExportedAt?.ToUniversalTime());
    }
    internal static async Task Revise(ArchiveStore.Session db,string kind,Guid id,int version,string text,string action)
    {
        var (entityTable,key,table,field)=Layout(kind);
        await db.Exec($"INSERT INTO archive.{table}({key},version,{field}) VALUES($1,$2,$3)",id,version+1,text);
        await db.Exec($"UPDATE archive.{entityTable} SET archive_modified_at=clock_timestamp() WHERE id=$1",id);
        await db.Exec("INSERT INTO archive.audit(action,target,payload) VALUES($1,$2,jsonb_build_object('version',$3::int))",
            action,id,version+1);
    }
    // Only fixed-line replacements are safe to combine without a diff editor.
    internal static string? Combine(string basis,string local,string incoming)
    {
        var b=basis.Split('\n'); var l=local.Split('\n'); var n=incoming.Split('\n');
        if(b.Length!=l.Length || n.Length!=l.Length || b.Length<2) return null;
        for(int i=0;i<b.Length;i++)
        {
            if(l[i]==b[i]) l[i]=n[i];
            else if(n[i]!=b[i] && l[i]!=n[i]) return null;
        }
        return string.Join('\n',l);
    }

    internal async Task Observe(ArchiveStore.Session db, Edition item,bool added)
    {
        stop.ThrowIfCancellationRequested();
        if((progress.Added+progress.Updated+progress.Skipped+progress.Conflicts)%100==0)await heartbeat();
        if(!await db.Insert("""
            INSERT INTO archive.import_versions(entity,object_id,fingerprint,source_at,run_id)
            VALUES($1,$2,$3,$4,$5) ON CONFLICT DO NOTHING
            """,item.Kind,item.Id,Evidence(item),item.At?.ToUniversalTime(),run))
        { progress.Skipped++;return; }
        if(added)
        {
            await SaveHead(db,item,0,run); progress.Added++;return;
        }

        // Separate SELECT after acquiring the lock observes edits that committed while waiting.
        var (table,_,_,_)=Layout(item.Kind);
        await db.Exec($"SELECT id FROM archive.{table} WHERE id=$1 FOR UPDATE",item.Id);
        var current=await Current(db,item.Kind,item.Id);
        var heads=await db.Rows("SELECT to_jsonb(h) FROM archive.import_heads h WHERE entity=$1 AND object_id=$2",item.Kind,item.Id);
        var original=current.GetProperty("original").GetString()!;
        var text=current.GetProperty("text").GetString()!;
        var version=current.GetProperty("version").GetInt32();
        var basis=original;
        var managed=0;
        // Creation time alone cannot date a pre-migration revision.
        var stamp=ImportIdentity.Updated(current.GetProperty("raw"));
        if(heads.Length!=0)
        {
            var head=heads[0];
            basis=head.GetProperty("source_text").GetString()!;
            managed=head.GetProperty("managed_version").GetInt32();
            stamp=head.GetProperty("source_at").ValueKind==JsonValueKind.String ? head.GetProperty("source_at").GetDateTimeOffset().ToUniversalTime() : null;
        }
        if(stamp is null&&current.GetProperty("source_time").ValueKind==JsonValueKind.String)
            stamp=current.GetProperty("source_time").GetDateTimeOffset().ToUniversalTime();
        if(item.Kind!="chat")
        {
            var profile=item.Kind=="profile";
            var variants=profile?"profile_variants":"message_variants";
            var key=profile?"record_id":"message_id";
            var raw=item.Raw?.GetRawText()??"{}";
            if(original!=item.Text || !JsonElement.DeepEquals(current.GetProperty("raw"),item.Raw??Empty))
                await db.Exec($"""
                    INSERT INTO archive.{variants}(id,{key},text,raw,hash)
                    SELECT $1,$2,$3,$4::jsonb,$5 WHERE NOT EXISTS(
                        SELECT FROM archive.{variants} WHERE {key}=$2 AND (hash=$5 OR text=$3 AND raw=$4::jsonb))
                    ON CONFLICT DO NOTHING
                    """,Ids.Stable(variants,item.Id.ToString(),item.Hash),item.Id,item.Text,raw,item.Hash);
        }
        if(item.At<stamp) { progress.Skipped++;return; }
        if(basis==item.Text)
        {
            await SaveHead(db,item with {At=item.At??stamp},managed,run);
            if(item.At>stamp)await Supersede(db,item.Kind,item.Id,item.At);
            if(heads.Length==0||item.Kind=="chat") progress.Skipped++; else progress.Updated++;
            return;
        }
        // Some Claude exports omit both text and content for a whole thread.
        // Fill only an untouched empty placeholder for the very same revision.
        // Non-empty alternatives and owner edits still require comparison.
        if(item.Kind=="message" && item.At.HasValue && item.At==stamp &&
            version==0 && managed==0 && basis.Length==0 && text.Length==0 &&
            !string.IsNullOrWhiteSpace(item.Text) && !current.GetProperty("archived").GetBoolean() &&
            current.GetProperty("raw") is { ValueKind:JsonValueKind.Object } prior &&
            item.Raw is { ValueKind:JsonValueKind.Object } next &&
            prior.TryGetProperty("content",out var blocks) && blocks.ValueKind==JsonValueKind.Array &&
            blocks.GetArrayLength()==0 && ExportNormalizer.String(prior,"uuid") is {Length:>0} uuid &&
            ExportNormalizer.String(next,"uuid")==uuid && ExportNormalizer.String(prior,"sender") is {} sender &&
            ExportNormalizer.String(next,"sender")==sender && ImportIdentity.Updated(prior)==stamp &&
            ImportIdentity.Updated(next)==stamp)
        {
            await Revise(db,item.Kind,item.Id,version,item.Text,"import-update");
            await SaveHead(db,item,1,run);
            progress.Updated++;
            return;
        }
        // Never order exports by arrival, ZIP metadata or filesystem time.
        if(!item.At.HasValue || !stamp.HasValue || item.At==stamp)
        {
            await Conflict(db,item,"order",basis); return;
        }
        var owner=version!=managed;
        var changed=owner ? Combine(basis,text,item.Text) : item.Text;
        if(current.GetProperty("archived").GetBoolean() || changed is null)
        {
            await Conflict(db,item,current.GetProperty("archived").GetBoolean()?"archived":"edit",basis);
            return;
        }
        if(changed!=text) await Revise(db,item.Kind,item.Id,version,changed,owner?"import-merge":"import-update");
        await SaveHead(db,item,owner?-1:version+(changed==text?0:1),run);
        await Supersede(db,item.Kind,item.Id,item.At);
        progress.Updated++;
    }
    private static readonly JsonElement Empty=JsonSerializer.SerializeToElement(new {});
    private static Task Supersede(ArchiveStore.Session db,string entity,Guid id,DateTimeOffset? at)
        =>db.Exec("""
            UPDATE archive.import_conflicts SET resolution='superseded',resolved_at=now()
            WHERE entity=$1 AND object_id=$2 AND resolution IS NULL
              AND ((reason='order' AND source_at IS NULL) OR source_at < $3::timestamptz)
            """,entity,id,at);
    internal static async Task Resolve(ArchiveStore.Session db,Guid conflict,ImportDecision choice)
    {
        var rows=await db.Rows("SELECT to_jsonb(c) FROM archive.import_conflicts c WHERE id=$1 AND resolution IS NULL FOR UPDATE",conflict);
        if(rows.Length==0)throw new InvalidOperationException("Конфликт уже обработан.");
        var row=rows[0];var kind=row.GetProperty("entity").GetString()!;
        var id=row.GetProperty("object_id").GetGuid();
        if(choice.Action is not ("keep" or "accept" or "merge"))throw new ArgumentException("Неверное решение.");
        if(kind=="identity")
        {
            if(choice.Action!="keep") throw new ArgumentException("Проверь идентификатор в оригинале.");
        }
        else
        {
            var (table,_,_,_)=Layout(kind);
            await db.Exec($"SELECT id FROM archive.{table} WHERE id=$1 FOR UPDATE",id);
            var current=await Current(db,kind,id);
            var version=current.GetProperty("version").GetInt32();
            if(version!=choice.ExpectedVersion)throw new InvalidOperationException("Запись изменилась. Обнови сравнение.");
            var incoming=row.GetProperty("incoming").GetString()!;
            var at=row.GetProperty("source_at").ValueKind==JsonValueKind.String?row.GetProperty("source_at").GetDateTimeOffset().ToUniversalTime():(DateTimeOffset?)null;
            var text=choice.Action switch {"keep"=>current.GetProperty("text").GetString()!, "accept"=>incoming, _=>choice.Text};
            if(text==null || (kind=="chat" && (string.IsNullOrWhiteSpace(text)||text.Length>500)))
                throw new ArgumentException("Проверь текст решения.");
            if(await db.Scalar<bool>("SELECT EXISTS(SELECT FROM archive.import_heads WHERE entity=$1 AND object_id=$2 AND source_at>$3::timestamptz)",kind,id,at))
                throw new InvalidOperationException("Появилась более новая версия источника.");
            await Revise(db,kind,id,version,text,"import-"+choice.Action);
            var edition=new Edition(kind,id,incoming,row.GetProperty("fingerprint").GetString()!,at);
            await SaveHead(db,edition,choice.Action=="accept"?version+1:-1,row.GetProperty("run_id").GetGuid());
            await Supersede(db,kind,id,at);
        }
        await db.Exec("UPDATE archive.import_conflicts SET resolution=$2,resolved_at=now() WHERE id=$1",conflict,choice.Action);
    }
}

public sealed partial class ArchiveStore
{
    public async Task<JsonElement[]> ImportConflicts()
    {
        await using var db=await Open(Human);
        return await db.Rows("""
            SELECT jsonb_build_object('id',c.id,'entity',c.entity,'reason',c.reason,'created',c.created_at,
                'source',r.source,'account',r.account,'file',r.source_file,'preview',left(c.incoming,100))
            FROM archive.import_conflicts c JOIN archive.import_runs r ON r.id=c.run_id
            WHERE resolution IS NULL ORDER BY c.created_at,c.id
            """);
    }
    public async Task<object> ImportComparison(Guid id)
    {
        await using var db=await Open(Human);
        var rows=await db.Rows("SELECT to_jsonb(c) FROM archive.import_conflicts c WHERE id=$1 AND resolution IS NULL",id);
        if(rows.Length==0)throw new KeyNotFoundException();
        var c=rows[0];var kind=c.GetProperty("entity").GetString()!;
        var current=kind=="identity"?default:await ImportMerge.Current(db,kind,c.GetProperty("object_id").GetGuid());
        return new {basis=c.GetProperty("base_text"),incoming=c.GetProperty("incoming"),
            local=kind=="identity"?"":current.GetProperty("text").GetString(),
            version=kind=="identity"?0:current.GetProperty("version").GetInt32()};
    }
    public async Task ResolveImport(Guid id, ImportDecision choice)
    {
        await WriteGate.WaitAsync();
        try
        {
            await using var db=await Open(Human);
            await ImportMerge.Resolve(db,id,choice);
            await db.Commit();
        }
        finally{WriteGate.Release();}
    }
}
