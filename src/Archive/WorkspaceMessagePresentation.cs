namespace Alexish.Archive;

public sealed partial class ArchiveStore
{
    // Keep scrolling responses compact. Raw payloads and revision details are fetched on demand.
    private const string WorkspaceMessagePresentation = """
        'details',jsonb_strip_nulls(jsonb_build_object(
            'model',coalesce(
                CASE WHEN jsonb_typeof(m.raw#>'{metadata,model_slug}')='string' THEN left(m.raw#>>'{metadata,model_slug}',160) END,
                CASE WHEN jsonb_typeof(m.raw->'model')='string' THEN left(m.raw->>'model',160) END),
            'recipient',CASE WHEN jsonb_typeof(m.raw->'recipient')='string' THEN left(m.raw->>'recipient',160) END,
            'format',CASE WHEN jsonb_typeof(m.raw#>'{content,content_type}')='string' THEN left(m.raw#>>'{content,content_type}',100) END,
            'channel',CASE WHEN jsonb_typeof(m.raw->'channel')='string' THEN left(m.raw->>'channel',100) END,
            'tokens',(
                SELECT jsonb_object_agg(fact.key,fact.value)
                FROM jsonb_each(CASE WHEN jsonb_typeof(measurement.usage)='object' THEN measurement.usage ELSE '{}' END) fact
                WHERE fact.key IN ('input_tokens','output_tokens','prompt_tokens','completion_tokens','total_tokens','reasoning_tokens',
                    'cache_creation_input_tokens','cache_read_input_tokens')
                    AND jsonb_typeof(fact.value)='number'
            ),
            'cost',CASE
                WHEN jsonb_typeof(m.raw->'cost') IN ('number','string') THEN to_jsonb(left(m.raw->>'cost',100))
                WHEN jsonb_typeof(measurement.usage->'cost') IN ('number','string') THEN to_jsonb(left(measurement.usage->>'cost',100))
                WHEN jsonb_typeof(m.raw#>'{metadata,cost}') IN ('number','string') THEN to_jsonb(left(m.raw#>>'{metadata,cost}',100))
            END,
            'currency',coalesce(CASE WHEN jsonb_typeof(m.raw->'currency')='string' THEN left(m.raw->>'currency',12) END,
                CASE WHEN jsonb_typeof(measurement.usage->'currency')='string' THEN left(measurement.usage->>'currency',12) END,
                CASE WHEN jsonb_typeof(m.raw#>'{metadata,currency}')='string' THEN left(m.raw#>>'{metadata,currency}',12) END),
            'has_raw',m.raw<>'{}'::jsonb AND m.raw<>'null'::jsonb,
            'has_reasoning',m.raw ?| array['agent_thinking_traces','thinking_trace'] OR m.raw @> '{"fragments":[{"type":"THINK"}]}'::jsonb OR m.raw ?| array['thinking','reasoning','reasoning_content','analysis','thoughts']
                OR coalesce(m.raw->'metadata','{}') ?| array['thinking','reasoning','reasoning_content','analysis','thoughts']
                OR m.role='reasoning' OR m.raw->>'channel'='analysis'
                OR EXISTS (SELECT 1 FROM jsonb_array_elements(structure.blocks) part WHERE part->>'type' IN ('thinking','reasoning','redacted_thinking','analysis')),
            'has_calls',m.raw @> '{"fragments":[{"type":"TOOL_SEARCH"}]}'::jsonb OR
                m.raw @> '{"fragments":[{"type":"TOOL_OPEN"}]}'::jsonb OR m.raw ?| array['tool_calls','function_call'] OR
                EXISTS (SELECT 1 FROM jsonb_array_elements(structure.blocks) part WHERE part->>'type' IN ('tool_use','tool_call','function_call','mcp_tool_use')),
            'has_results',m.raw ? 'web_search_results' OR m.raw @> '{"fragments":[{"type":"TOOL_SEARCH"}]}'::jsonb OR
                m.raw @> '{"fragments":[{"type":"TOOL_OPEN"}]}'::jsonb OR m.raw ?| array['tool_result','tool_results'] OR
                EXISTS (SELECT 1 FROM jsonb_array_elements(structure.blocks) part WHERE part->>'type' IN ('tool_result','function_call_output','mcp_tool_result')),
            'has_artifacts',m.raw ?| array['artifact','artifacts'] OR
                EXISTS (SELECT 1 FROM jsonb_array_elements(structure.blocks) part WHERE part->>'type' IN ('artifact','document','code','json','table')),
            'has_system',m.raw ? 'system_prompt' OR coalesce(m.raw->'metadata','{}') ? 'system_prompt' OR
                EXISTS (SELECT 1 FROM jsonb_array_elements(structure.blocks) part WHERE part->>'type' IN ('system','system_prompt')),
            'has_instructions',m.raw ?| array['instructions','developer_instructions'] OR
                coalesce(m.raw->'metadata','{}') ?| array['instructions','developer_instructions'] OR
                EXISTS (SELECT 1 FROM jsonb_array_elements(structure.blocks) part WHERE part->>'type' IN ('instruction','instructions','developer'))
        )),
        'blocks',CASE WHEN e.version IS NULL THEN (
            SELECT coalesce(jsonb_agg(block ORDER BY n),'[]')
            FROM (
                SELECT part.n, CASE
                    WHEN jsonb_typeof(part.value)='string' THEN jsonb_build_object('text',left(part.value#>>'{}',24000))
                    WHEN part.value->>'type' IN ('text','input_text','output_text') AND jsonb_typeof(part.value->'text')='string'
                        THEN jsonb_build_object('text',left(part.value->>'text',24000))
                    WHEN part.value ? 'asset_pointer' OR part.value ? 'image_url' OR part.value->>'type' IN ('image','input_image','image_asset_pointer')
                        OR part.value->>'content_type'='image_asset_pointer'
                        THEN jsonb_build_object('image',left(coalesce(substring(part.value->>'asset_pointer' FROM '^(?:file-service|sediment)://([^/]+)'),
                            part.value->>'file_id',part.value->>'id',CASE WHEN part.value->>'type'='input_image' THEN 'embedded-image:'||part.n END,''),250))
                END AS block
                FROM jsonb_array_elements(structure.blocks) WITH ORDINALITY AS part(value,n)
                WHERE part.n<=80
            ) parts WHERE block IS NOT NULL
        ) END
        """;

    private const string WorkspaceMessageStructure = """
        CROSS JOIN LATERAL (
            SELECT CASE
                WHEN jsonb_typeof(m.raw#>'{content,parts}')='array' THEN m.raw#>'{content,parts}'
                WHEN jsonb_typeof(m.raw->'content')='array' THEN m.raw->'content'
                WHEN jsonb_typeof(m.raw->'content_blocks')='array' THEN m.raw->'content_blocks'
                WHEN jsonb_typeof(m.raw->'parts')='array' THEN m.raw->'parts'
                ELSE '[]'
            END AS blocks
        ) structure
        CROSS JOIN LATERAL (
            SELECT coalesce(m.raw->'usage',m.raw#>'{metadata,usage}',m.raw#>'{metadata,token_usage}',m.raw->'token_usage') AS usage
        ) measurement
        """;
}
