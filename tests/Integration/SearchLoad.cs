using Alexish.Archive;
using System.Diagnostics;

internal static class SearchLoad
{
    // Program creates a fresh cluster. Do not populate an existing archive.
    internal static async Task Run(ArchiveStore store, int messages)
    {
        if (messages is < 10000 or > 1000000 || messages % 10000 != 0)
            throw new ArgumentOutOfRangeException(nameof(messages), "Use a multiple of 10000 up to 1000000.");
        var collection = Ids.Stable("collection", "Kimi");
        var chats = (messages + 31) / 32;
        await using (var db = await store.Open(ArchiveStore.Human))
        {
            if (await db.Scalar<bool>("SELECT EXISTS(SELECT FROM archive.chats)"))
                throw new InvalidOperationException("Expected an empty fixture");
            await db.Exec("""
                INSERT INTO archive.chats(id,collection_id,source,account,external_id,title,model_access,hidden)
                SELECT md5('bench.chat.'||i)::uuid,$1,'Kimi','synthetic',i::text,'Sample '||i,i%4<>0,i%5=0
                FROM generate_series(1,$2::int) s(i)
                """, collection, chats);
            await db.Commit();
        }
        using var reader = new StreamReader(typeof(SearchLoad).Assembly.GetManifestResourceStream("search-load.sql")!);
        var insert = await reader.ReadToEndAsync();
        for (int i = 0; i < messages; i += 1000)
        {
            await using var db = await store.Open(ArchiveStore.Human);
            await db.Exec(insert, i + 1, i + 1000);
            await db.Commit();
            if ((i + 1000) % 10000 == 0) Console.WriteLine($"Generated {i + 1000}/{messages}");
        }
        var profile = await store.CreateProfile(new("Search scalability", "agent", [collection], null));
        var agent = await store.Authenticate(profile.Token) ?? throw new InvalidOperationException();
        await using var check = await store.Open(ArchiveStore.Human);
        Console.WriteLine(await check.Scalar<string>("""
            SELECT json_build_object('messages',count(*),'bytes',sum(octet_length(text)),
                'longest',max(octet_length(text)),'chunks',(SELECT count(*) FROM archive.search_chunks))::text
            FROM archive.messages
            """));
        // Independent expected counts from the fixture, including hidden chats.
        int Expected(int interval, bool restricted = false) => Enumerable.Range(1, messages / interval)
            .Select(i => (i * interval - 1) / 32 + 1).Distinct()
            .Count(chat => chat % 5 != 0 && (!restricted || chat % 4 != 0));
        foreach (var (term, mode, interval) in new[] {
            ("UncommonPacket", "words", 997), ("проект", "words", 10),
            ("Проект", "literal", 10), ("EndOfLargeDocument", "words", 10000) })
        {
            var expected = Expected(interval);
            for (int run = 1; run <= 5; run++)
            {
                var timer = Stopwatch.StartNew();
                var result = await store.WorkspaceItems(new(Text:term, Mode:mode, Limit:10), CancellationToken.None);
                var elapsed = timer.ElapsedMilliseconds;
                if (result.GetProperty("total").GetInt32() != expected ||
                    result.GetProperty("items").GetArrayLength() != Math.Min(expected, 10))
                    throw new Exception($"Wrong page for {term}");
                Console.WriteLine($"Owner {term} {mode} #{run}: {expected} hits, {elapsed} ms");
            }
        }
        foreach (var mode in new[] { "words", "literal" })
        {
            var timer = Stopwatch.StartNew();
            var hits = await store.Search(agent, "UncommonPacket", mode, limit:10);
            var elapsed = timer.ElapsedMilliseconds;
            var ids = hits.Select(row => row.GetProperty("id").GetGuid()).ToArray();
            if (ids.Length != Math.Min(10, Expected(997, true)) ||
                await check.Scalar<long>("""
                    SELECT count(*) FROM archive.messages m JOIN archive.chats c ON c.id=m.chat_id
                    WHERE m.id=ANY($1) AND c.model_access AND NOT c.hidden AND m.position%997=0
                    """, (object)ids) != ids.Length)
                throw new Exception($"Unexpected agent page for {mode}");
            Console.WriteLine($"Agent {mode}: {ids.Length} rows, {elapsed} ms");
        }
    }
}
