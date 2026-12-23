using System.Reflection;
using Alexish.Archive;
using Npgsql;

namespace Integration;

// Runs the real Upgrade.Prepare once on a compact schema-28 archive with both
// audit forms, then executes every control distortion inside a database
// transaction that is rolled back. The production private Verify method must
// reject each one; a clean schema after rollback must still pass.
internal static class UpgradeCheckpointChecks
{
    public static async Task Run(string freshRoot,string pgBin,Action<bool,string> check)
    {
        var source=Path.Combine(freshRoot,"archive");
        var fixture=await UpgradeFlowChecks.CreateFixture(source,pgBin,true);
        var job=new Upgrade(pgBin,new WorkspaceOperations.Operation("setup"));
        var prepared=await job.Prepare(source);
        check(job.OriginalVersion==28&&Directory.Exists(prepared)&&
              UpgradeFlowChecks.TreeDigest(fixture.Root)==fixture.TreeDigest&&
              File.ReadAllText(Path.Combine(fixture.Root,"schema.version")).Trim()=="28",
            "checkpoint fixture: real Upgrade.Prepare succeeds on schema 28 with both audit forms and leaves the source unchanged");
        var settings=Settings.Load(prepared);var secrets=settings.Secrets();
        await using var runtime=new PostgresRuntime(prepared,pgBin,settings,secrets);
        await runtime.Start(requireExisting:true);
        await using var admin=new NpgsqlConnection(new NpgsqlConnectionStringBuilder{Host="127.0.0.1",
            Port=settings.DatabasePort,Database="alexish_archive",Username="postgres",Password=secrets.Admin}.ConnectionString);
        await admin.OpenAsync();
        long auditSequenceValue;bool auditSequenceCalled;
        await using(var sequenceReader=await new NpgsqlCommand(
            "SELECT last_value,is_called FROM archive.audit_id_seq",admin).ExecuteReaderAsync())
        {
            await sequenceReader.ReadAsync();
            auditSequenceValue=sequenceReader.GetInt64(0);auditSequenceCalled=sequenceReader.GetBoolean(1);
        }
        var verifyMethod=typeof(Upgrade).GetMethod("Verify",BindingFlags.Instance|BindingFlags.NonPublic)
            ??throw new InvalidOperationException("Upgrade.Verify not found");
        async Task Exec(string sql)
        {
            await using var command=new NpgsqlCommand(sql,admin);
            await command.ExecuteNonQueryAsync();
        }
        async Task<bool> Rejects(params string[] statements)
        {
            await Exec("BEGIN");
            try
            {
                foreach(var statement in statements)await Exec(statement);
                try
                {
                    if(verifyMethod.Invoke(job,[admin]) is not Task task)
                        throw new InvalidOperationException("Upgrade.Verify did not return a task");
                    await task;
                    return false;
                }
                catch(InvalidDataException){return true;}
                catch(PostgresException){return true;}
            }
            finally
            {
                await Exec("ROLLBACK");
                // Sequences are not transactional in PostgreSQL; undo the
                // identity allocation of synthetic INSERT tamper rows so the
                // clean archive still has its original sequence state.
                await Exec($"SELECT setval('archive.audit_id_seq',{auditSequenceValue},{(auditSequenceCalled?"true":"false")})");
            }
        }
        async Task ExpectRejected(string name,params string[] statements)
            =>check(await Rejects(statements),"verify rejects tamper: "+name);

        await ExpectRejected("удалена обычная строка audit",
            "DELETE FROM archive.audit WHERE action='existing-action'");
        await ExpectRejected("удалена сохранённая строка memory bundle",
            "DELETE FROM archive.audit WHERE action='memory-merge-preserve' AND payload ? 'snapshotId'");
        await ExpectRejected("удалена malformed-строка audit с data без sha256",
            "DELETE FROM archive.audit WHERE action='memory-merge-preserve' AND payload->>'note'='no-bundle-marker'");
        await ExpectRejected("добавлена строка audit с NULL-полями",
            """INSERT INTO archive.audit(action,target,payload) VALUES('memory-merge-preserve',NULL,'{"snapshotId":42}'::jsonb)""");
        await ExpectRejected("удалена и добавлена другая строка audit с тем же содержимым (новый id)",
            "DELETE FROM archive.audit WHERE action='existing-action'",
            "INSERT INTO archive.audit(action,target,payload) VALUES('existing-action','"+fixture.ChatProxyId+"','{\"marker\":\"upgrade-audit-marker\"}'::jsonb)");
        await ExpectRejected("изменён payload обычной строки audit",
            """UPDATE archive.audit SET payload='{"marker":"changed-audit"}'::jsonb WHERE action='existing-action'""");
        await ExpectRejected("удалена ссылка snapshotId у сохранённой строки audit",
            "UPDATE archive.audit SET payload=payload - 'snapshotId' WHERE action='memory-merge-preserve' AND payload ? 'snapshotId'");
        await ExpectRejected("изменён sha256 в metadata-строке audit",
            """UPDATE archive.audit SET payload=jsonb_set(payload,'{sha256}',to_jsonb(repeat('0',64))) WHERE action='memory-merge-preserve' AND payload ? 'snapshotId'""");
        await ExpectRejected("изменено содержимое owner-only снимка памяти",
            """UPDATE archive.memory_preservation_snapshots SET payload='{"text":"tampered-snapshot"}'::jsonb""");
        await ExpectRejected("снимок подменён с пересчитанным sha256 и обновлёнными ссылками metadata",
            """UPDATE archive.memory_preservation_snapshots SET payload='{"text":"tampered-consistent"}'::jsonb, sha256=encode(sha256(convert_to(('{"text":"tampered-consistent"}'::jsonb)::text,'UTF8')),'hex')""",
            """UPDATE archive.audit a SET payload=jsonb_set(a.payload,'{sha256}',to_jsonb(s.sha256)) FROM archive.memory_preservation_snapshots s WHERE a.action='memory-merge-preserve' AND a.payload ? 'version' AND s.id=CASE WHEN jsonb_typeof(a.payload->'snapshotId')='number' THEN (a.payload->>'snapshotId')::bigint ELSE NULL END""");
        await ExpectRejected("добавлен лишний снимок памяти",
            """INSERT INTO archive.memory_preservation_snapshots(record_id,sha256,payload) VALUES(gen_random_uuid(),repeat('a',64),'{"extra":true}'::jsonb)""");

        await ExpectRejected("возвращена очищенная proxy-дата чата",
            $"""UPDATE archive.chats SET source_updated_at=timestamptz '2024-02-03 04:05:06+00' WHERE id='{fixture.ChatProxyId}'""");
        await ExpectRejected("стёрта достоверная дата поставщика у чата",
            $"UPDATE archive.chats SET source_updated_at=NULL WHERE id='{fixture.ChatProviderId}'");
        await ExpectRejected("возвращён старый source_time вложения вместо linked_message_time",
            $"UPDATE archive.attachments SET source_time=linked_message_time,linked_message_time=NULL WHERE id='{fixture.AttachmentId}'");
        await ExpectRejected("изменено имя вложения",
            $"UPDATE archive.attachments SET name='changed-attachment.txt' WHERE id='{fixture.AttachmentId}'");
        await ExpectRejected("изменено исходное DSH-событие",
            "UPDATE archive.event_originals SET payload='{\"seq\":1,\"type\":\"tool/call\",\"arguments\":\"tampered-event\"}'::jsonb WHERE id='"+fixture.EventId+"'");

        await ExpectRejected("искажено новое поле messages.source_created_at",
            $"UPDATE archive.messages SET source_created_at=timestamptz '1998-01-01 00:00:00+00' WHERE id='{fixture.MessageProxyId}'");
        await ExpectRejected("обнулено новое поле messages.archive_added_at",
            $"UPDATE archive.messages SET archive_added_at=NULL WHERE id='{fixture.MessageProxyId}'");
        await ExpectRejected("заполнено новое поле messages.source_updated_at вопреки отсутствию даты в raw",
            $"UPDATE archive.messages SET source_updated_at=timestamptz '1998-01-01 00:00:00+00' WHERE id='{fixture.MessageProxyId}'");
        await ExpectRejected("искажено новое поле messages.exported_at",
            $"UPDATE archive.messages SET exported_at=timestamptz '1998-01-01 00:00:00+00' WHERE id='{fixture.MessageProxyId}'");
        await ExpectRejected("заполнено новое поле messages.archive_modified_at без правки",
            $"UPDATE archive.messages SET archive_modified_at=timestamptz '1998-01-01 00:00:00+00' WHERE id='{fixture.MessageProxyId}'");
        await ExpectRejected("искажено новое поле event_originals.source_created_at",
            $"UPDATE archive.event_originals SET source_created_at=timestamptz '1998-01-01 00:00:00+00' WHERE id='{fixture.EventId}'");
        await ExpectRejected("обнулено новое поле event_originals.archive_added_at",
            $"UPDATE archive.event_originals SET archive_added_at=NULL WHERE id='{fixture.EventId}'");
        await ExpectRejected("заполнено новое поле event_originals.source_updated_at",
            $"UPDATE archive.event_originals SET source_updated_at=timestamptz '1998-01-01 00:00:00+00' WHERE id='{fixture.EventId}'");
        await ExpectRejected("заполнено новое поле event_originals.exported_at",
            $"UPDATE archive.event_originals SET exported_at=timestamptz '1998-01-01 00:00:00+00' WHERE id='{fixture.EventId}'");
        await ExpectRejected("заполнено новое поле event_originals.archive_modified_at",
            $"UPDATE archive.event_originals SET archive_modified_at=timestamptz '1998-01-01 00:00:00+00' WHERE id='{fixture.EventId}'");

        if(verifyMethod.Invoke(job,[admin]) is not Task clean)throw new InvalidOperationException();
        var accepted=true;
        try { await clean; }
        catch(InvalidDataException){accepted=false;}
        check(accepted,"after every tamper rollback the clean migrated archive still passes verification");
        check(UpgradeFlowChecks.TreeDigest(fixture.Root)==fixture.TreeDigest&&
              File.ReadAllText(Path.Combine(fixture.Root,"schema.version")).Trim()=="28",
            "all rejected control distortions leave the original schema-28 archive byte-for-byte preserved");
        await runtime.StopVerified();
        NpgsqlConnection.ClearAllPools();
    }
}
