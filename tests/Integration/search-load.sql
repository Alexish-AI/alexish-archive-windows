-- Run only through SearchLoad on an empty synthetic fixture. One batch of messages.
INSERT INTO archive.messages(id,chat_id,external_id,role,text,raw,hash,position)
SELECT md5('bench.message.'||i)::uuid, md5('bench.chat.'||((i-1)/32+1))::uuid,
       i::text, 'user', body, '{}', md5(body), i
FROM generate_series($1::int,$2::int) s(i)
CROSS JOIN LATERAL (
    SELECT 'record '||i||' '||
        CASE WHEN i%10=0 THEN 'Проект Alpha API ' ELSE '' END ||
        CASE WHEN i%997=0 THEN 'UncommonPacket ' ELSE '' END ||
        repeat('Пример Markdown **LongText** identifier_'||md5(i::text)||' source data 0123456789. ',45)||
        CASE WHEN i%10000=0 THEN repeat('long document with code and unicode 🦉 ',3000)||'EndOfLargeDocument' ELSE '' END AS body
) v;
