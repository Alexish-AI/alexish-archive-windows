using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Alexish.Archive;

public sealed record ModelConfirmation(bool Confirmed);

public sealed record ArchiveModelEdit(
    string Name, string Provider, string Endpoint, string Model, string? ApiKey,
    Guid[]? Collections, string[]? Sources, string[]? Types, string[]? Tasks,
    int ContextCharacters = 14000, int OutputTokens = 500, int DayTokens = 100000,
    int MonthTokens = 1000000, decimal? InputPrice = null, decimal? OutputPrice = null,
    decimal? DayUsd = null, decimal? MonthUsd = null, bool ClearKey = false);

internal sealed record ArchiveModel(
    Guid Id, string Name, string Provider, string Endpoint, string Model, string ProtectedKey,
    Guid[] Collections, string[] Sources, string[] Types, string[] Tasks,
    int ContextCharacters, int OutputTokens, int DayTokens, int MonthTokens,
    decimal? InputPrice, decimal? OutputPrice, decimal? DayUsd, decimal? MonthUsd)
{
    [JsonIgnore] public string? ReviewedScope { get; init; }
    [JsonIgnore] public string LegacyReviewStamp=>CalculateReviewStamp();
    public ArchiveModel MemoryOnly() => Only("memory");
    public ArchiveModel Only(string type) => this with {Types=[type],ReviewedScope=ReviewStamp};
    [JsonIgnore] public string ReviewStamp=>ReviewedScope??CalculateReviewStamp();
    private string CalculateReviewStamp()=>Ids.Hash(JsonSerializer.Serialize(new
    {
        Id,Provider,Endpoint,Model,Collections,Sources,Types,Tasks,ContextCharacters,OutputTokens,DayTokens,MonthTokens,InputPrice,OutputPrice,DayUsd,MonthUsd
    },Settings.Json));

    public object Public() => new
    {
        Id,Name,Provider,Endpoint,Model,hasKey=ProtectedKey.Length>0,Collections,Sources,Types,Tasks,
        ContextCharacters,OutputTokens,DayTokens,MonthTokens,InputPrice,OutputPrice,DayUsd,MonthUsd,reviewStamp=ReviewStamp
    };

    public string Secret() => ProtectedKey.Length == 0 ? "" : Encoding.UTF8.GetString(
        ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey),null,DataProtectionScope.CurrentUser));

    public decimal? Cost(int input, int output) => InputPrice.HasValue && OutputPrice.HasValue
        ? (input*InputPrice.Value+output*OutputPrice.Value)/1_000_000m : null;
}

internal sealed class ArchiveModels(string root)
{
    private readonly string path=Path.Combine(root,"llm-connections.json");
    private readonly SemaphoreSlim gate=new(1,1);
    internal string FilePath => path;
    public static readonly string[] AvailableTypes=["chat","file","memory"];
    public static readonly string[] AvailableTasks=["search","projects","memory","vision","classify",ArchiveStore.ChatClassificationTask];
    private static readonly JsonSerializerOptions Json = Settings.Json;

    public async Task<ArchiveModel[]> List()
    {
        await gate.WaitAsync();
        try { return await ListCurrent(); }
        finally { gate.Release(); }
    }

    private async Task<ArchiveModel[]> ListCurrent()
    {
        try
        {
            await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            return await JsonSerializer.DeserializeAsync<ArchiveModel[]>(file,Json) ?? [];
        }
        catch(FileNotFoundException) { return []; }
    }

    public async Task<ArchiveModel> Get(Guid id) =>
        (await List()).FirstOrDefault(model=>model.Id==id) ?? throw new KeyNotFoundException();

    public async Task<Guid> Save(Guid? id,ArchiveModelEdit edit)
    {
        await gate.WaitAsync();
        try
        {
            var all=await ListCurrent();
            var next=Prepare(id,edit,all);
            await Write([..all.Where(item=>item.Id!=next.Id),next]);
            return next.Id;
        }
        finally { gate.Release(); }
    }

    private static ArchiveModel Prepare(Guid? id,ArchiveModelEdit edit,ArchiveModel[] all)
    {
        var name=edit.Name?.Trim() ?? "";
        var model=edit.Model?.Trim() ?? "";
        var endpoint=Endpoint(edit.Endpoint);
        var collections=(edit.Collections ?? []).Distinct().ToArray();
        var sources=(edit.Sources ?? []).Distinct().ToArray();
        var types=(edit.Types ?? []).Distinct().ToArray();
        var tasks=(edit.Tasks ?? []).Distinct().ToArray();
        if (name.Length is < 1 or > 100 || model.Length is < 1 or > 280 ||
            name.Contains('\0') || model.Contains('\0') ||
            edit.Provider is not ("openai-compatible" or "anthropic") ||
            collections.Length > 100 || collections.Contains(Guid.Empty) ||
            sources.Length > 100 || sources.Any(source=>string.IsNullOrWhiteSpace(source)||source.Length>500||source.Contains('\0')) ||
            types.Any(type=>!AvailableTypes.Contains(type)) || tasks.Any(task=>!AvailableTasks.Contains(task)) ||
            edit.ContextCharacters is < 2000 or > 60000 || edit.OutputTokens is < 64 or > 2000 ||
            edit.DayTokens is < 100 or > 100_000_000 || edit.MonthTokens < edit.DayTokens || edit.MonthTokens > 1_000_000_000 ||
            edit.InputPrice is < 0 or > 100000 || edit.OutputPrice is < 0 or > 100000 ||
            edit.DayUsd is <= 0 or > 100000 || edit.MonthUsd is <= 0 or > 100000 ||
            (edit.DayUsd.HasValue || edit.MonthUsd.HasValue) && (!edit.InputPrice.HasValue || !edit.OutputPrice.HasValue) ||
            edit.DayUsd > edit.MonthUsd ||
            edit.ApiKey is {Length: > 4096} || edit.ApiKey?.IndexOfAny(['\r','\n','\0'])>=0)
            throw new ArgumentException("Проверь параметры модели, область доступа и лимиты.");
        var previous=id.HasValue ? all.FirstOrDefault(item=>item.Id==id) ?? throw new KeyNotFoundException() : null;
        var key="";
        if (!edit.ClearKey && !string.IsNullOrWhiteSpace(edit.ApiKey))
            key=Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(edit.ApiKey.Trim()),null,DataProtectionScope.CurrentUser));
        else if (!edit.ClearKey && previous?.Endpoint==endpoint.AbsoluteUri && previous.Provider==edit.Provider)
            key=previous.ProtectedKey;
        return new ArchiveModel(id ?? Guid.NewGuid(),name,edit.Provider,endpoint.AbsoluteUri,model,key,collections,sources,types,tasks,
            edit.ContextCharacters,edit.OutputTokens,edit.DayTokens,edit.MonthTokens,edit.InputPrice,edit.OutputPrice,edit.DayUsd,edit.MonthUsd);
    }

    public async Task Remove(Guid id)
    {
        await gate.WaitAsync();
        try { await Write((await ListCurrent()).Where(model=>model.Id!=id).ToArray()); }
        finally { gate.Release(); }
    }

    private async Task Write(ArchiveModel[] list)
    {
        GuardedFiles.WriteAllTextAtomic(path,JsonSerializer.Serialize(list,Json),"сохранение моделей");
        await Task.CompletedTask;
    }

    internal async Task<ModelsTransaction> BeginTransactionAsync()
    {
        await gate.WaitAsync();
        try { return new(this,[..await ListCurrent()]); }
        catch { gate.Release(); throw; }
    }

    internal sealed class ModelsTransaction(ArchiveModels owner,List<ArchiveModel> all):IDisposable
    {
        internal Guid Add(ArchiveModelEdit edit)
        {
            var next=Prepare(null,edit,all.ToArray());
            all.RemoveAll(item=>item.Id==next.Id);all.Add(next);
            return next.Id;
        }
        internal string Serialize() => JsonSerializer.Serialize(all.ToArray(),Json);
        public void Dispose() => owner.gate.Release();
    }

    public static Uri Endpoint(string? input)
    {
        if (input is null || input.Length>1500 || !Uri.TryCreate(input.Trim(),UriKind.Absolute,out var uri) ||
            uri.UserInfo.Length!=0 || uri.Query.Length!=0 || uri.Fragment.Length!=0 ||
            (uri.Scheme!="https" && !(uri.Scheme=="http" && uri.IsLoopback)))
            throw new ArgumentException("Укажи базовый адрес API по HTTPS или локальный HTTP.");
        return new Uri(uri.AbsoluteUri.TrimEnd('/')+"/");
    }
}
