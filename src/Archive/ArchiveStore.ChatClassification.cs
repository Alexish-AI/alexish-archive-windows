using System.Text.Json;

namespace Alexish.Archive;

public sealed partial class ArchiveStore
{
    internal const string ChatClassificationTask="classify-chats";
    internal static readonly string[] ChatCategories=["work","development","learning","creative","personal","other"];
    private const int ChatClassificationSamplesPerEnd=2;
    private const int ChatClassificationMaxExcerptLength=180;
    private const int ChatClassificationTitleLength=170;
    private const int ChatClassificationSourceLength=80;
    internal const int ChatClassificationMaxContext=2*(
        ChatClassificationTitleLength+ChatClassificationSourceLength+(2*ChatClassificationSamplesPerEnd+1)*ChatClassificationMaxExcerptLength)+100;

    private const string ChatClassificationScope = $"""
        {ModelChatVisible} AND c.collection_id=ANY($1::uuid[]) AND c.source=ANY($2::text[]) AND 'chat'=ANY($3::text[])
        AND NOT EXISTS(SELECT 1 FROM archive.chat_categories WHERE chat_id=c.id)
        """;

    private const string ChatClassificationCandidates = $"""
        SELECT 'chat' AS entity,c.id,c.id AS record_id,0 AS version,-1 AS part,0 AS slice
        FROM archive.chats c
        WHERE {ChatClassificationScope}
            AND EXISTS(SELECT 1 FROM archive.messages m WHERE m.chat_id=c.id AND m.role IN ('user','human','assistant'))
            AND NOT EXISTS(SELECT 1 FROM archive.model_processed p
                WHERE p.model_id=$4 AND p.task=$5 AND p.entity='chat' AND p.object_id=c.id
                    AND p.record_id=c.id AND p.version=0 AND p.part=-1 AND p.slice=0)
            AND NOT EXISTS(
                SELECT 1 FROM archive.model_findings f JOIN archive.model_jobs j ON j.id=f.job_id
                JOIN archive.model_job_parts p ON p.job_id=f.job_id AND p.position=f.position
                WHERE j.task=$5 AND NOT f.resolved AND p.object_id=c.id)
        """;

    private async Task<ModelPart[]> ChatClassificationBatch(ArchiveModel model,ModelJob job,CancellationToken cancel)
    {
        await using var db=await Open(Human);
        // Excerpts from the beginning, middle and end of the chat.
        var excerptLength=Math.Min(ChatClassificationMaxExcerptLength,
            (model.ContextCharacters-1400)/(2*(2*ChatClassificationSamplesPerEnd+1)));
        var rows=await db.RowsCancelable($"""
            WITH {WantedJobParts}
            SELECT jsonb_build_object('position',p.position,'id',p.object_id,'entity',p.entity,
                'name',CASE WHEN excerpts.text IS NOT NULL THEN left(coalesce(title.title,c.title),{ChatClassificationTitleLength}) END,
                'source',left(c.source,{ChatClassificationSourceLength}),'chatId',c.id,
                'added',c.created_at,'text',excerpts.text)
            FROM wanted p
            LEFT JOIN archive.chats c ON c.id=p.object_id AND ({ChatClassificationScope})
            LEFT JOIN LATERAL (SELECT title FROM archive.chat_edits WHERE chat_id=c.id ORDER BY version DESC LIMIT 1) title ON true
            LEFT JOIN LATERAL (
                SELECT string_agg((CASE WHEN m.role='assistant' THEN 'assistant' ELSE 'user' END)||': '||
                    coalesce(edit.text,left(m.text,$6)),chr(10) ORDER BY chosen.position,chosen.id) AS text
                FROM (
                    (SELECT id,position FROM archive.messages WHERE chat_id=c.id AND role IN ('user','human','assistant')
                        ORDER BY position,id LIMIT {ChatClassificationSamplesPerEnd})
                    UNION
                    (SELECT id,position FROM archive.messages WHERE chat_id=c.id AND role IN ('user','human','assistant')
                        ORDER BY position DESC,id DESC LIMIT {ChatClassificationSamplesPerEnd})
                    UNION
                    (SELECT id,position FROM archive.messages WHERE chat_id=c.id AND role IN ('user','human','assistant')
                        ORDER BY position,id LIMIT 1 OFFSET (SELECT count(*)/2 FROM archive.messages
                            WHERE chat_id=c.id AND role IN ('user','human','assistant')))
                ) chosen
                JOIN archive.messages m ON m.id=chosen.id
                LEFT JOIN LATERAL (
                    SELECT left(text,$6) AS text FROM archive.message_edits WHERE message_id=m.id ORDER BY version DESC LIMIT 1
                ) edit ON true
            ) excerpts ON true
            ORDER BY p.position
            """,cancel,model.Collections,model.Sources,model.Types,job.Id,1,excerptLength);
        return rows.Select(row=>row.Deserialize<ModelPart>(Settings.Json)!).ToArray();
    }

    private static Task<bool> ApplyChatCategory(Session db,Guid chat,string category,ArchiveModel model) =>
        db.Scalar<bool>($"""
            WITH permitted AS (
                SELECT c.id FROM archive.chats c
                WHERE c.id=$1 AND {ModelChatVisible} AND c.collection_id=ANY($3::uuid[]) AND c.source=ANY($4::text[])
                    AND 'chat'=ANY($5::text[])
                FOR NO KEY UPDATE
            ), added AS (
                INSERT INTO archive.chat_categories(chat_id,category) SELECT id,$2 FROM permitted
                ON CONFLICT(chat_id) DO NOTHING RETURNING 1
            ) SELECT EXISTS(SELECT 1 FROM added)
            """,chat,category,model.Collections,model.Sources,model.Types);
}
