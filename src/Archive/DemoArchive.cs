using System.Text.Json;

namespace Alexish.Archive;

// Enables a local API stand-in only in an explicitly started, marked demo archive.
internal static class DemoArchive
{
    private const string Marker="alexish synthetic demo v1";
    private static readonly string[] DemoTasks=["search","projects","memory","classify","vision",ArchiveStore.ChatClassificationTask];
    internal static void RequireMarker(string root)
    {
        var marker=Path.Combine(root,".alexish-demo");
        if(!File.Exists(marker) || File.ReadAllText(marker).Trim()!=Marker)
            throw new InvalidOperationException("The selected folder is not an Alexish demo archive.");
    }

    internal static async Task Prepare(string root,string localUrl)
    {
        RequireMarker(root);
        var selections=new[]{Ids.Stable("collection","ChatGPT"),Ids.Stable("collection","Claude"),Ids.Stable("collection","Kimi")};
        var models=new ArchiveModels(root);
        var existing=(await models.List()).FirstOrDefault(model=>model.Model=="demo-local" && model.Name=="Demo LLM (local)");
        var endpoint=localUrl+"/demo/v1/";
        if(existing?.Endpoint==endpoint && existing.Tasks.Contains(ArchiveStore.ChatClassificationTask))return;
        await models.Save(existing?.Id,new ArchiveModelEdit("Demo LLM (local)","openai-compatible",endpoint,"demo-local",null,
            selections,["ChatGPT","Claude","Kimi"],["chat","file","memory"],DemoTasks,
            DayTokens:1_000_000,MonthTokens:10_000_000,InputPrice:0,OutputPrice:0));
    }

    internal static IResult Reply(JsonElement payload)
    {
        if(!payload.TryGetProperty("model",out var model) || model.GetString()!="demo-local" ||
            !payload.TryGetProperty("messages",out var messages) || messages.GetArrayLength()==0)return Results.BadRequest();
        var system=messages[0].TryGetProperty("content",out var instructions)&&instructions.ValueKind==JsonValueKind.String ? instructions.GetString()??"":"";
        var content=messages[messages.GetArrayLength()-1].GetProperty("content");
        string reply;
        if(content.ValueKind==JsonValueKind.Array)
            reply="Демонстрационное описание. Локальный имитатор вернул этот пример без распознавания изображения.";
        else if(system.StartsWith(ModelQueue.ChatClassificationPrompt,StringComparison.Ordinal))
            reply="""{"name":"work","description":"Пример категории для демонстрационного чата.","category":"work","items":[1],"confidence":0.91}""";
        else if(system.Contains("категорию",StringComparison.OrdinalIgnoreCase))
            reply="""{"name":"Демонстрационная категория","description":"Пример ответа на искусственных данных.","category":"knowledge","items":[1],"confidence":0.91}""";
        else if(system.Contains("направление работы",StringComparison.OrdinalIgnoreCase))
            reply="""{"name":"Демонстрационный проект","description":"Пример предложения по разрешённым фрагментам.","items":[1],"confidence":0.91}""";
        else if(system.Contains("противоречие",StringComparison.OrdinalIgnoreCase))
            reply="""{"name":"Проверка записей","description":"Пример предложения проверить две искусственные записи.","items":[1,2],"confidence":0.91}""";
        else if(system.Contains("локальному поиску",StringComparison.OrdinalIgnoreCase))
            reply="""["горизонт","Атлас"]""";
        else if(system.Contains("разрешённым выдержкам",StringComparison.OrdinalIgnoreCase))
            reply="""{"answer":"Демонстрационный ответ локального имитатора.","sources":[]}""";
        else reply="OK";
        return Results.Json(new {choices=new[]{new {message=new {content=reply}}},usage=new {prompt_tokens=24,completion_tokens=12}});
    }
}
