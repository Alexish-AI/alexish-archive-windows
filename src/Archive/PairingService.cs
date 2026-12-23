using System.Text.RegularExpressions;
namespace Alexish.Archive;

public sealed class PairingService(ArchiveStore store,Settings settings,string root,Health health)
{
    public static bool ValidOrigin(string origin)=>Regex.IsMatch(origin,"^chrome-extension://[a-p]{32}$");
    private sealed class Request
    {
        public Guid Id=Guid.NewGuid();public required string Ticket;public required string Origin;public required string Account;public required string[] Sources;public DateTimeOffset Expires=DateTimeOffset.UtcNow.AddMinutes(10);public string State="pending";public Dictionary<string,object>? Connections;
    }
    private readonly object gate=new();private readonly List<Request> requests=[];
    private static readonly string[] supported=["ChatGPT","Claude","Gemini","Grok","Kimi","DeepSeek"];
    public object Start(string origin,string account,string[] sources)
    {
        if(!ValidOrigin(origin)||string.IsNullOrWhiteSpace(account)||account.Length>256||sources.Length==0||sources.Length>6||sources.Any(s=>!supported.Contains(s)))throw new ArgumentException("Неверные параметры подключения");
        lock(gate)
        {
            requests.RemoveAll(r=>r.Expires<DateTimeOffset.UtcNow);if(requests.Count(r=>r.State=="pending")>=5)throw new InvalidOperationException("Слишком много ожидающих подключений");
            var request=new Request{Ticket=Ids.Token(),Origin=origin,Account=account,Sources=sources.Distinct().ToArray()};requests.Add(request);health.Set("pairing","yellow","Расширение ожидает твоего разрешения в разделе подключений");return new{id=request.Id,ticket=request.Ticket,expires=request.Expires};
        }
    }
    public object[] Pending(){lock(gate)return requests.Where(r=>r.State=="pending"&&r.Expires>DateTimeOffset.UtcNow).Select(r=>(object)new{id=r.Id,origin=r.Origin,account=r.Account,sources=r.Sources,expires=r.Expires}).ToArray();}
    public object Poll(string ticket,string origin){lock(gate){var r=requests.FirstOrDefault(r=>r.Origin==origin&&Ids.Equal(r.Ticket,ticket)&&r.Expires>DateTimeOffset.UtcNow)??throw new KeyNotFoundException();return new{state=r.State,connections=r.Connections,account=r.Account,expires=r.Expires};}}
    public void Finish(string ticket,string origin){lock(gate){requests.RemoveAll(r=>r.Origin==origin&&Ids.Equal(r.Ticket,ticket));if(!requests.Any(r=>r.State=="pending"))health.Clear("pairing");}}
    public void Reject(Guid id){lock(gate){var r=requests.FirstOrDefault(r=>r.Id==id)??throw new KeyNotFoundException();if(r.State!="pending")throw new InvalidOperationException("Подключение уже обработано");r.State="rejected";if(!requests.Any(r=>r.State=="pending"))health.Clear("pairing");}}
    public async Task Approve(Guid id,string[] selected,string url)
    {
        Request r;lock(gate){r=requests.FirstOrDefault(r=>r.Id==id&&r.Expires>DateTimeOffset.UtcNow)??throw new KeyNotFoundException();if(r.State!="pending")throw new InvalidOperationException("Подключение уже обработано");if(selected.Length==0||selected.Any(s=>!r.Sources.Contains(s)))throw new ArgumentException("Выбери запрошенные сервисы");r.State="approving";}
        var connections=new Dictionary<string,object>();var created=new List<Guid>();
        try
        {
            foreach(var source in selected.Distinct())
            {var collection=Ids.Stable("collection",source);var profile=await store.CreateProfile(new("Расширение · "+source+" · "+r.Account,"collector",[collection],collection));created.Add(profile.Id);connections[source]=new{url,token=profile.Token,collection,account=r.Account,enabled=source is not ("Claude" or "ChatGPT"),initialHistory=source is not ("Claude" or "ChatGPT")};}
            await SettingsPersistence.Gate.WaitAsync();
            try{SettingsPersistence.Update(settings,root,candidate=>candidate.ExtensionOrigins=candidate.ExtensionOrigins.Append(r.Origin).Distinct().ToArray());}
            finally{SettingsPersistence.Gate.Release();}
            lock(gate){r.Connections=connections;r.State="approved";if(!requests.Any(x=>x.State=="pending"))health.Clear("pairing");}
        }
        catch{foreach(var profile in created)await store.DisableProfile(profile);lock(gate)r.State="rejected";throw;}
    }
}
