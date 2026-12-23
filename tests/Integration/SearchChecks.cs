using Alexish.Archive;
using System.Text.Json;

internal static class SearchChecks
{
    internal static async Task Run(ArchiveStore store, Action<bool,string> check)
    {
        check(NativeText.OpenArchive("ru")=="Открыть Alexish Archive" &&
            NativeText.OpenArchive("en")=="Open Alexish Archive", "название команды трея на двух языках");
        var collection=Ids.Stable("collection","Локальные");
        var profile=await store.CreateProfile(new("Search fixture","agent",[collection],null));
        var agent=(await store.Authenticate(profile.Token))!;
        var human=ArchiveStore.Human;
        const string text="🦉 İ ⟦not a hit⟧ **ПрОекТАМИ** MixedCase документы. <script>alert(1)</script> C:\\Path\\a_b%45! end";
        async Task<Guid> Insert(string id,string body)=>await store.Ingest(human,collection,
            new("Локальные","search-checks",id,id,null,null,[new("m","user",body)]));
        var original=await Insert("first",text);
        var other=await Insert("second","ПРОЕКТАМИ MixedCase C:\\Path\\aZbother45! end");
        var denied=await Insert("third","ПРОЕКТАМИ MixedCase C:\\Path\\a_b%45! end");
        await store.Toggle(denied,false);
        var first=Ids.Stable("message",original.ToString(),"m");
        var hits=await store.Search(agent,"проект MixedCase","words");
        var excerpt=hits.Single(x=>x.GetProperty("id").GetGuid()==first).GetProperty("snippet").GetString()!;
        check(hits.Length==2 && excerpt.Contains("⟦ПрОекТАМИ⟧") && excerpt.Contains("⟦MixedCase⟧") &&
            excerpt.Contains("🦉 İ") && !excerpt.Contains("⟦not a hit⟧"), "регистр, расширение при lower, emoji и буквальные маркеры");
        check((await store.Search(agent,"\"проект mixedcase\"","words")).Length==2,
            "фраза на двух языках и запрет чата");
        foreach(var term in new[]{"C:\\Path\\a_b%45!","a_b%45!","⟦not a hit⟧","🦉","<script>","%45!"})
        {
            var found=await store.Search(agent,term,"literal");
            check(found.Length==1 && found[0].GetProperty("id").GetGuid()==first,"буквальный поиск и RLS для "+term);
        }
        check((await store.Search(agent,"C:\\PATH\\a_b%45!","literal")).Length==0,"регистр пути с метасимволами");
        async Task<JsonElement> Items(WorkspaceQuery query)=>await store.WorkspaceItems(query,CancellationToken.None);
        var query=new WorkspaceQuery(Text:"MixedCase",Mode:"literal",Types:["chat"],Sources:["Локальные"],Limit:1);
        var a=await Items(query);
        var b=await Items(query with {Offset=1});
        check(a.GetProperty("total").GetInt32()==3 &&
            a.GetProperty("items")[0].GetProperty("id").GetGuid()!=b.GetProperty("items")[0].GetProperty("id").GetGuid(),
            "фильтр владельца, порядок и разные страницы");
        await store.Edit(first,new("EditedNeedle",0));
        check((await store.Search(agent,"a_b%45!","literal")).Length==0 &&
            (await store.Search(agent,"EditedNeedle","literal")).Length==1,"индекс ищет актуальную редакцию");
        var byDate=await Items(query with {Text="EditedNeedle",Sort="changed",ChangedFrom=DateTimeOffset.UtcNow.AddDays(-1)});
        var byName=await Items(query with {Text="EditedNeedle",Sort="name"});
        check(byName.GetProperty("items")[0].GetProperty("changed").GetDateTimeOffset()==
              byDate.GetProperty("items")[0].GetProperty("changed").GetDateTimeOffset(),
              "дата правки идентична при вычислении до и после пагинации");
        await store.Hide(other);
        check((await Items(query)).GetProperty("total").GetInt32()==1 &&
              (await Items(query with {Archive="only"})).GetProperty("total").GetInt32()==1 &&
              (await store.Search(agent,"MixedCase","literal")).Length==0,"скрытые и запрещённые чаты изолированы");
        var crossing=await Insert("large",new string('x',7970)+" CaseSensitiveCrossBoundary"+new string('Y',33000));
        check((await store.Search(agent,"CaseSensitiveCrossBoundaryYYY","literal")).Single().GetProperty("chat_id").GetGuid()==crossing,
              "буквальное совпадение пересекает границу фрагмента");
        await using var db=await store.Open(human);
        check(await db.Scalar<bool>("SELECT to_regclass('archive.search_chunks_literal') IS NOT NULL"),
              "миграция создала триграммный индекс");
    }
}
