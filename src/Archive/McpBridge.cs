using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;

namespace Alexish.Archive;

public static class McpBridge
{
    public static async Task Run()
    {
        var url=Environment.GetEnvironmentVariable("ALEXISH_ARCHIVE_URL");var token=Environment.GetEnvironmentVariable("ALEXISH_ARCHIVE_TOKEN");
        var pin=Environment.GetEnvironmentVariable("ALEXISH_ARCHIVE_TLS_SHA256");
        if(!Uri.TryCreate(url,UriKind.Absolute,out var baseUrl) || string.IsNullOrEmpty(token) ||
            baseUrl.UserInfo.Length!=0 || baseUrl.Query.Length!=0 || baseUrl.Fragment.Length!=0 || baseUrl.AbsolutePath!="/" ||
            !(baseUrl.Scheme=="http" && baseUrl.Host=="127.0.0.1" ||
              baseUrl.Scheme=="https" && IPAddress.TryParse(baseUrl.Host,out var ip) && AgentLan.Private(ip) && pin is {Length:64} && pin.All(Uri.IsHexDigit)))
        {await Console.Error.WriteLineAsync("Настрой ALEXISH_ARCHIVE_URL и ALEXISH_ARCHIVE_TOKEN. Для локального HTTPS укажи ALEXISH_ARCHIVE_TLS_SHA256.");return;}
        using var handler=new HttpClientHandler { AllowAutoRedirect=false,UseProxy=false };
        if(baseUrl.Scheme=="https")
        {
            var expected=Convert.FromHexString(pin!);
            handler.ServerCertificateCustomValidationCallback=(_,certificate,_,errors)=>certificate is not null &&
                (errors & ~SslPolicyErrors.RemoteCertificateChainErrors)==SslPolicyErrors.None &&
                certificate.NotBefore.ToUniversalTime()<=DateTime.UtcNow && certificate.NotAfter.ToUniversalTime()>DateTime.UtcNow &&
                CryptographicOperations.FixedTimeEquals(SHA256.HashData(certificate.RawData),expected);
        }
        using var client=new HttpClient(handler){BaseAddress=baseUrl,Timeout=TimeSpan.FromSeconds(30)};client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",token);
        string? line;
        while((line=await Console.In.ReadLineAsync()) is not null)
        {
            if(line.Length>1024*1024){await Console.Error.WriteLineAsync("Запрос MCP слишком большой");continue;}
            JsonNode? id=null;
            try
            {
                var request=JsonNode.Parse(line)??throw new ArgumentException();id=request["id"]?.DeepClone();if(id is null)continue;
                var method=request["method"]?.GetValue<string>();object result;
                if(method=="initialize")result=new{protocolVersion="2025-06-18",capabilities=new{tools=new{listChanged=false}},serverInfo=new{name="alexish-archive",version=typeof(McpBridge).Assembly.GetName().Version?.ToString(3)}};
                else if(method=="ping")result=new{};
                else if(method=="tools/list")result=new{tools=Tools()};
                else if(method=="tools/call")
                {
                    var p=request["params"]!;var name=p["name"]!.GetValue<string>();var args=p["arguments"]??new JsonObject();
                    if(name=="archive_file"){result=await File(client,Guid.Parse(args["id"]!.GetValue<string>()));await Write(new{jsonrpc="2.0",id,result});continue;}
                    if(name=="archive_redeem")
                    {
                        var ticket=Guid.Parse(args["ticket"]!.GetValue<string>());
                        result=await Redeem(client,ticket,Number(args,"offset",0),Number(args,"length",6000));
                        await Write(new{jsonrpc="2.0",id,result});continue;
                    }
                    var route=name switch
                    {
                        "archive_collections"=>"/api/agent/collections",
                        "archive_chats"=>"/api/agent/chats?offset="+Number(args,"offset",0)+"&limit="+Number(args,"limit",50)+Source(args),
                        "archive_projects"=>"/api/agent/projects?offset="+Number(args,"offset",0)+"&limit="+Number(args,"limit",50),
                        "archive_project"=>"/api/agent/projects/"+Guid.Parse(args["id"]!.GetValue<string>())+"?offset="+Number(args,"offset",0)+"&limit="+Number(args,"limit",50),
                        "archive_libraries"=>"/api/agent/libraries?offset="+Number(args,"offset",0)+"&limit="+Number(args,"limit",50),
                        "archive_library"=>"/api/agent/libraries/"+Guid.Parse(args["id"]!.GetValue<string>())+"?offset="+Number(args,"offset",0)+"&limit="+Number(args,"limit",50),
                        "archive_chat"=>"/api/agent/chats/"+Guid.Parse(args["id"]!.GetValue<string>())+"?offset="+Number(args,"offset",0)+"&limit="+Number(args,"limit",50)+"&eventOffset="+Number(args,"eventOffset",0)+"&eventLimit="+Number(args,"eventLimit",50),
                        "archive_search"=>"/api/agent/search?q="+Uri.EscapeDataString(args["query"]!.GetValue<string>())+"&mode="+(args["technical"]?.GetValue<bool>()==true?"technical_":"")+(args["literal"]?.GetValue<bool>()==true?"literal":"words")+"&offset="+Number(args,"offset",0)+"&limit="+Number(args,"limit",100)+Source(args),
                        "archive_memory"=>"/api/agent/memories?q="+Uri.EscapeDataString(args["query"]?.GetValue<string>()??"")+"&offset="+Number(args,"offset",0)+"&limit="+Number(args,"limit",50)+"&literal="+(args["literal"]?.GetValue<bool>()==true?"true":"false")+Source(args),
                        "archive_record"=>"/api/agent/records/"+Uri.EscapeDataString(args["kind"]!.GetValue<string>())+"/"+Guid.Parse(args["id"]!.GetValue<string>())+"?offset="+Number(args,"offset",0)+"&length="+Number(args,"length",6000)+"&raw="+(args["raw"]?.GetValue<bool>()==true?"true":"false"),
                        _=>throw new ArgumentException("Неизвестный инструмент")
                    };
                    using var response=await client.GetAsync(route);var body=await response.Content.ReadAsStringAsync();
                    result=response.IsSuccessStatusCode?new{content=new[]{new{type="text",text=body}},isError=false}:new{content=new[]{new{type="text",text="Данные недоступны для этого подключения (HTTP "+(int)response.StatusCode+")."}},isError=true};
                }
                else{await Write(new{jsonrpc="2.0",id,error=new{code=-32601,message="Method not found"}});continue;}
                await Write(new{jsonrpc="2.0",id,result});
            }
            catch(Exception){if(id is not null)await Write(new{jsonrpc="2.0",id,error=new{code=-32602,message="Запрос не выполнен. Проверь параметры и подключение архива."}});}
        }
    }
    private static object[] Tools()=>[
        new{name="archive_redeem",description="Однократное чтение с допуском, выданным владельцем для одного объекта. Для двоичных файлов используй HTTP.",inputSchema=new{type="object",properties=new{ticket=new{type="string",format="uuid"},offset=new{type="integer",minimum=0},length=new{type="integer",minimum=1,maximum=10000}},required=new[]{"ticket"},additionalProperties=false}},
        new{name="archive_collections",description="Доступные этому подключению коллекции архива",inputSchema=new{type="object",properties=new{},additionalProperties=false}},
        new{name="archive_chats",description="Страница разрешённых чатов. Продолжай по offset; закрытые чаты не выдаются. source фильтрует по источнику.",inputSchema=new{type="object",properties=new{offset=new{type="integer",minimum=0},limit=new{type="integer",minimum=1,maximum=500},source=new{type="string",description="Источник: ChatGPT, Claude, DeepSeek, Gemini, Grok, Codex и другие; несколько значений через запятую"}},additionalProperties=false}},
        new{name="archive_projects",description="Проекты, явно разрешённые этому подключению.",inputSchema=new{type="object",properties=new{offset=new{type="integer",minimum=0},limit=new{type="integer",minimum=1,maximum=100}},additionalProperties=false}},
        new{name="archive_project",description="Страница ссылок на доступные объекты одного разрешённого проекта.",inputSchema=new{type="object",properties=new{id=new{type="string",format="uuid"},offset=new{type="integer",minimum=0},limit=new{type="integer",minimum=1,maximum=100}},required=new[]{"id"},additionalProperties=false}},
        new{name="archive_libraries",description="Библиотеки, явно разрешённые этому подключению.",inputSchema=new{type="object",properties=new{offset=new{type="integer",minimum=0},limit=new{type="integer",minimum=1,maximum=100}},additionalProperties=false}},
        new{name="archive_library",description="Страница доступных объектов одной разрешённой библиотеки.",inputSchema=new{type="object",properties=new{id=new{type="string",format="uuid"},offset=new{type="integer",minimum=0},limit=new{type="integer",minimum=1,maximum=100}},required=new[]{"id"},additionalProperties=false}},
        new{name="archive_chat",description="Страница сообщений и событий. Длинный текст обрезан до 6000 символов; продолжение читает archive_record.",inputSchema=new{type="object",properties=new{id=new{type="string",format="uuid"},offset=new{type="integer",minimum=0},limit=new{type="integer",minimum=1,maximum=200},eventOffset=new{type="integer",minimum=0},eventLimit=new{type="integer",minimum=0,maximum=200}},required=new[]{"id"},additionalProperties=false}},
        new{name="archive_search",description="Русские и английские слова и фразы; literal=true для точного текста, technical=true для команд, результатов и контекста в событиях. source фильтрует по источнику или нескольким источникам через запятую.",inputSchema=new{type="object",properties=new{query=new{type="string",maxLength=1000},literal=new{type="boolean"},technical=new{type="boolean"},offset=new{type="integer",minimum=0},limit=new{type="integer",minimum=1,maximum=200},source=new{type="string",description="Источник или несколько источников через запятую"}},required=new[]{"query"},additionalProperties=false}},
        new{name="archive_memory",description="Поиск и страница явно разрешённых записей памяти и промптов. Продолжение текста читает archive_record. source фильтрует по источнику или нескольким источникам через запятую.",inputSchema=new{type="object",properties=new{query=new{type="string",maxLength=1000},offset=new{type="integer",minimum=0},limit=new{type="integer",minimum=1,maximum=200},literal=new{type="boolean"},source=new{type="string",description="Источник или несколько источников через запятую"}},additionalProperties=false}},
        new{name="archive_record",description="Фрагмент разрешённого сообщения, события или памяти. kind: message/event/memory; offset в символах; raw=true читает исходные метаданные.",inputSchema=new{type="object",properties=new{id=new{type="string",format="uuid"},kind=new{type="string",@enum=new[]{"message","event","memory"}},offset=new{type="integer",minimum=0},length=new{type="integer",minimum=1,maximum=30000},raw=new{type="boolean"}},required=new[]{"id","kind"},additionalProperties=false}},
        new{name="archive_file",description="Разрешённое вложение: изображение до 16 МиБ или текст до 1 МиБ. Для остальных файлов возвращаются сведения и защищённый адрес HTTP.",inputSchema=new{type="object",properties=new{id=new{type="string",format="uuid"}},required=new[]{"id"},additionalProperties=false}}
    ];
    private static int Number(JsonNode args,string name,int fallback)=>args[name]?.GetValue<int>()??fallback;
    private static string Source(JsonNode args)=>args["source"]?.GetValue<string>() is {Length:>0} value?"&source="+Uri.EscapeDataString(value):"";
    private static async Task<object> Redeem(HttpClient client,Guid ticket,int offset,int length)
    {
        var route=$"/api/agent/archive/{ticket}/read?offset={offset}&length={length}&textOnly=true";
        using var request=new HttpRequestMessage(HttpMethod.Post,route);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead);
        var text=response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : (int)response.StatusCode==415 ?
            "Файл доступен через защищённый HTTP-маршрут. Допуск ещё можно использовать." : "Архивный допуск недоступен.";
        return new{content=new[]{new{type="text",text}},isError=!response.IsSuccessStatusCode};
    }
    private static async Task<object> File(HttpClient client,Guid id)
    {
        using var info=await client.GetAsync("/api/agent/file-info/"+id);if(!info.IsSuccessStatusCode)return new{content=new[]{new{type="text",text="Вложение недоступно для этого подключения."}},isError=true};
        var metadata=JsonSerializer.Deserialize<JsonElement>(await info.Content.ReadAsStringAsync());var size=metadata.GetProperty("size").GetInt64();var mime=metadata.GetProperty("mime").GetString()!;
        var image=mime is "image/png" or "image/jpeg" or "image/gif" or "image/webp";
        if((image&&size<=16*1024*1024)||(size<=1024*1024&&(mime.StartsWith("text/")||mime is "application/json" or "application/xml")))
        {
            using var response=await client.GetAsync("/api/agent/files/"+id);if(!response.IsSuccessStatusCode)return new{content=new[]{new{type="text",text="Оригинал вложения не подтверждён."}},isError=true};
            var bytes=await response.Content.ReadAsByteArrayAsync();return image?(object)new{content=new[]{new{type="image",data=Convert.ToBase64String(bytes),mimeType=mime}},isError=false}:new{content=new[]{new{type="text",text=System.Text.Encoding.UTF8.GetString(bytes)}},isError=false};
        }
        return new{content=new[]{new{type="text",text=JsonSerializer.Serialize(new{file=metadata,url=new Uri(client.BaseAddress!,"/api/agent/files/"+id).AbsoluteUri,requires="Authorization: Bearer ключ этого подключения"})}},isError=false};
    }
    private static async Task Write(object value){await Console.Out.WriteLineAsync(JsonSerializer.Serialize(value));await Console.Out.FlushAsync();}
}
