using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alexish.Archive;

// Synthetic only: no personal exports or real archives are read by these checks.
internal static class ExportDetectionChecks
{
    private static byte[] Utf8(string value)=>Encoding.UTF8.GetBytes(value);

    private static string ChatGptJson(string id,string filler)=>
        "{\"filler\":\""+filler+"\",\"id\":\""+id+"\",\"title\":\"Fixture "+id+"\",\"create_time\":1700000000,"+
        "\"mapping\":{\"node\":{\"parent\":null,\"message\":{\"id\":\"m\",\"author\":{\"role\":\"user\"},"+
        "\"content\":{\"parts\":[\"Synthetic text\"]},\"update_time\":1700000000}}}}";

    private static string ClaudeJson(string id,string filler)=>
        "{\"filler\":\""+filler+"\",\"uuid\":\""+id+"\",\"name\":\"Fixture "+id+"\",\"created_at\":\"2025-01-01T10:00:00Z\","+
        "\"chat_messages\":[{\"uuid\":\"m1\",\"sender\":\"human\",\"text\":\"Synthetic text\"}]}";

    private static string EmptyClaudeJson(string id,string filler)=>
        "{\"filler\":\""+filler+"\",\"uuid\":\""+id+"\",\"name\":\"Fixture "+id+"\",\"created_at\":\"2025-01-01T10:00:00Z\","+
        "\"chat_messages\":[]}";

    private static byte[] Zip(params (string Path,byte[] Bytes)[] entries)
    {
        using var buffer=new MemoryStream();
        using(var archive=new ZipArchive(buffer,ZipArchiveMode.Create,true))
            foreach(var (path,bytes) in entries)
            {
                var entry=archive.CreateEntry(path);
                using var output=entry.Open();
                output.Write(bytes,0,bytes.Length);
            }
        return buffer.ToArray();
    }

    private static bool Potential(byte[] bytes)
    {
        using var stream=new MemoryStream(bytes,false);
        return ExportPackage.Potential(stream);
    }

    private static bool Has(byte[] bytes)
    {
        using var stream=new MemoryStream(bytes,false);
        return ExportPackage.HasImportData(stream);
    }

    private static bool HasWithoutThrow(byte[] bytes,out bool value)
    {
        try
        {
            using var stream=new MemoryStream(bytes,false);
            value=ExportPackage.HasImportData(stream);
            return true;
        }
        catch(Exception)
        {
            value=false;
            return false;
        }
    }

    private sealed class CountingStream : Stream
    {
        private readonly MemoryStream inner;
        internal long BytesRead {get;private set;}
        internal int MaxRequest {get;private set;}
        internal CountingStream(byte[] bytes)=>inner=new MemoryStream(bytes,false);
        public override bool CanRead=>true;
        public override bool CanSeek=>true;
        public override bool CanWrite=>false;
        public override long Length=>inner.Length;
        public override long Position{get=>inner.Position;set=>inner.Position=value;}
        public override void Flush(){}
        public override int Read(byte[] buffer,int offset,int count)
        {
            if(count>MaxRequest)MaxRequest=count;
            int n=inner.Read(buffer,offset,count);
            BytesRead+=n;
            return n;
        }
        public override int ReadByte()
        {
            int b=inner.ReadByte();
            if(b>=0)BytesRead++;
            return b;
        }
        public override long Seek(long offset,SeekOrigin origin)=>inner.Seek(offset,origin);
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }

    private sealed class FailingStream : MemoryStream
    {
        private readonly int failAfter;
        internal FailingStream(byte[] data,int failAfter):base(data,false)=>this.failAfter=failAfter;
        public override int Read(byte[] buffer,int offset,int count)
        {
            if(Position>=failAfter)throw new IOException("synthetic read failure");
            return base.Read(buffer,offset,(int)Math.Min(count,failAfter-Position));
        }
        public override int ReadByte()
        {
            if(Position>=failAfter)throw new IOException("synthetic read failure");
            return base.ReadByte();
        }
    }

    private static void Detect(Action<bool,string> check)
    {
        var filler=new string('a',70_000);

        // The old prefilter looked only at the first 64 KiB, so the filler
        // before every significant field used to hide a correct export.
        var gptBytes=Utf8("["+ChatGptJson("late-gpt",filler)+"]");
        check(Potential(gptBytes),"Potential: JSON-массив — кандидат");
        using(var stream=new MemoryStream(gptBytes,false))
        {
            check(ExportPackage.HasImportData(stream),"ChatGPT: поля после 65536 байт распознаны");
            check(stream.Position==0,"ChatGPT: позиция потока восстановлена после распознавания");
        }

        var pretty="\r\n\t  [\n  {\n    \"filler\": \""+filler+"\",\n    \"id\": \"pretty-gpt\",\n    \"title\": \"Fixture pretty\",\n"+
            "    \"mapping\": {\n      \"node\": {\n        \"message\": {\n          \"id\": \"m\",\n"+
            "          \"content\": { \"parts\": [\"Synthetic\"] },\n          \"author\": { \"role\": \"user\" }\n"+
            "        }\n      }\n    }\n  }\n]\n";
        var bom=new byte[]{0xEF,0xBB,0xBF}.Concat(Utf8(pretty)).ToArray();
        check(Potential(bom),"Potential: BOM и отступы перед массивом");
        check(Has(bom),"BOM и отступы: ChatGPT с content до author распознан");

        var padded=Utf8(new string(' ',70_000)+"[]");
        check(Potential(padded),"Potential: длинные пробелы перед массивом не мешают");
        check(!Has(padded),"Пустой JSON-массив не считается выгрузкой");

        var claudeBytes=Utf8("["+ClaudeJson("late-claude",filler)+"]");
        check(Has(claudeBytes),"Claude: chat_messages после 65536 байт распознан");
        check(Has(Utf8("["+ClaudeJson("late-claude-2",filler)+","+EmptyClaudeJson("empty-claude",filler)+"]")),
            "Claude: непустая и пустая беседы с поздними полями распознаны");
        check(Has(Utf8("["+EmptyClaudeJson("only-empty",filler)+"]")),
            "Claude: пустая беседа с uuid/name/created_at после 65536 байт распознана");
        check(Has(Utf8("[{\"\\u006dapping\":{\"node\":{\"message\":{\"author\":{\"role\":\"user\"},\"content\":{}}}}}]")),
            "Экранированный ключ mapping распознан структурно");

        // Large data: the scanner must not ask the stream for the whole file
        // and must stop as soon as the first real conversation is confirmed.
        var bigFiller=new string('b',2*1024*1024);
        var big=Utf8("["+ChatGptJson("big-gpt",bigFiller)+"]");
        var delayed=new CountingStream(big);
        check(ExportPackage.HasImportData(delayed),"Большой JSON: позднее поле найдено");
        check(delayed.MaxRequest<=64*1024,"Большой JSON: чтение буферами не более 64 КиБ");
        check(delayed.BytesRead>=big.Length,"Большой JSON: прочитаны данные до значимого поля");
        check(delayed.Position==0,"Большой JSON: позиция сброшена");

        var earlyBytes=Utf8("["+ChatGptJson("early-gpt","")+","+ChatGptJson("tail-gpt",bigFiller)+"]");
        var early=new CountingStream(earlyBytes);
        check(ExportPackage.HasImportData(early),"Большой JSON: первая беседа подтверждена");
        check(early.BytesRead<earlyBytes.Length/2,"Большой JSON: остаток файла не дочитан после подтверждения");
        check(early.Position==0,"Большой JSON: позиция сброшена и при раннем ответе");

        var negatives=new (string Name,string Json)[]
        {
            ("маркеры текстом","mapping chat_messages account_uuid conversation_id"),
            ("HTML с маркерами","<html>mapping chat_messages</html>"),
            ("маркеры в строке","[{\"mapping\":\"chat_messages account_uuid conversation_id\"}]"),
            ("mapping как строка","[{\"mapping\":\"not an object\"}]"),
            ("вложенный mapping","[{\"note\":{\"mapping\":{\"node\":{\"message\":{\"author\":{\"role\":\"user\"},\"content\":{}}}}}}]"),
            ("вложенный chat_messages","[{\"payload\":{\"chat_messages\":[{\"sender\":\"human\",\"text\":\"x\"}]}}]"),
            ("mapping без роли","[{\"mapping\":{\"node\":{\"message\":{\"author\":{},\"content\":{}}}}}]"),
            ("mapping без content","[{\"mapping\":{\"node\":{\"message\":{\"author\":{\"role\":\"user\"}}}}}]"),
            ("роль не строка","[{\"mapping\":{\"node\":{\"message\":{\"author\":{\"role\":1},\"content\":{}}}}}]"),
            ("пустой chat_messages без владельца","[{\"chat_messages\":[]}]"),
            ("Claude без text/content","[{\"uuid\":\"x\",\"name\":\"n\",\"created_at\":\"2025-01-01T00:00:00Z\",\"chat_messages\":[{\"sender\":\"human\"}]}]"),
            ("sender не строка","[{\"uuid\":\"x\",\"name\":\"n\",\"created_at\":\"2025-01-01T00:00:00Z\",\"chat_messages\":[{\"sender\":1,\"text\":\"x\"}]}]"),
            ("chat_messages не массив","[{\"uuid\":\"x\",\"name\":\"n\",\"created_at\":\"2025-01-01T00:00:00Z\",\"chat_messages\":{}}]"),
            ("DeepSeek JSON без ZIP","[{\"id\":\"ds\",\"title\":\"t\",\"messages\":[{\"id\":1,\"role\":\"USER\",\"fragments\":[]}]}]"),
            ("Grok backend без ZIP","{\"conversations\":[]}"),
            ("Grok backend в массиве","[{\"conversations\":[{\"conversation\":{\"id\":\"x\"}}]}]"),
            ("Archive только вручную","[{\"source\":\"ChatGPT\",\"account\":\"a\",\"messages\":[]}]"),
            ("случайный объект","[{\"id\":\"x\",\"title\":\"t\",\"messages\":[]}]"),
            ("случайный массив","[1,2,3]"),
            ("массив строк","[\"mapping\",\"chat_messages\"]")
        };
        foreach(var item in negatives)
            check(!Has(Utf8(item.Json)),"Посторонний файл не выгрузка: "+item.Name);

        check(!Potential(Utf8("{\"conversations\":[]}")),"Potential: JSON-объект не корневой массив");
        check(!Potential(Utf8("<html>mapping</html>")),"Potential: HTML не кандидат");
        check(!Potential(Array.Empty<byte>()),"Potential: пустой файл не кандидат");
        check(!Has(Array.Empty<byte>()),"Пустой файл не выгрузка");
        check(!Has(Utf8("   \r\n\t  ")),"Одни пробелы не выгрузка");
        var utf16=Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("["+ChatGptJson("utf16",filler)+"]")).ToArray();
        check(!Potential(utf16)&&!Has(utf16),"UTF-16 не поддерживается и отклоняется без исключения");
        check(!Has(new byte[]{0xEF,0xBB,0xBF}.Concat(Utf8("[{\"mapping\":\"chat_messages\"}]")).ToArray()),
            "BOM не превращает посторонний JSON в выгрузку");

        var malformed=new (string Name,string Json)[]
        {
            ("открытый массив","["),
            ("открытый объект","[{\"id\":\"x\""),
            ("обрыв mapping","[{\"mapping\":{\"node\":{\"message\":{\"author\":"),
            ("неверный escape","[{\"mapping\":{\"node\":{\"message\":{\"author\":{\"role\":\"us\\qer\"},\"content\":{}}}}}]"),
            ("незакрытая строка","[{\"id\":\"x\",\"title\":\"unterminated"),
            ("управляющий символ","[{\"id\":\"x\",\"title\":\"line\nbreak\"}]"),
            ("незакрытое сообщение","[{\"mapping\":{\"node\":{\"message\":{\"author\":{\"role\":\"user\"},\"content\":{}"),
            ("неверный литерал","[{\"id\":\"x\",\"flag\":tru}]"),
            ("завершающая запятая","[{\"id\":\"x\",}]")
        };
        foreach(var item in malformed)
        {
            var noThrow=HasWithoutThrow(Utf8(item.Json),out var value);
            check(noThrow&&!value,"Битый JSON: false без исключения: "+item.Name);
        }

        var failing=new FailingStream(gptBytes,1000);
        var threw=false;bool failingValue=true;
        try{failingValue=ExportPackage.HasImportData(failing);}
        catch(Exception){threw=true;}
        check(!threw&&!failingValue,"Обрыв чтения JSON: false без исключения");
        check(failing.Position==0,"Обрыв чтения JSON: позиция восстановлена");

        // ZIP detection stays signature/name based for the packed providers.
        var chatZip=Zip(("conversations.json",gptBytes));
        check(Potential(chatZip),"Potential: ZIP-сигнатура не изменена");
        using(var stream=new MemoryStream(chatZip,false))
        {
            check(ExportPackage.HasImportData(stream),"ZIP ChatGPT распознан по-прежнему");
            check(stream.Position==0,"ZIP: позиция восстановлена");
        }
        check(Has(Zip(("memories.json",Utf8("{\"account_uuid\":\"a\",\"conversations_memory\":\"Synthetic\"}")),
            ("projects/sample.json",Utf8("{\"uuid\":\"p\",\"name\":\"Synthetic\"}")))),"ZIP только с памятью/проектами распознан");
        check(Has(Zip(("manifest.json",Utf8("{\"export_format_version\":3}")),
            ("chat_session_index.json",Utf8("[]")),("chat_sessions/sample.json",Utf8("{\"id\":\"sample\",\"messages\":[]}")))),
            "ZIP DeepSeek распознан по-прежнему");
        check(Has(Zip(("Takeout/Мои действия/Приложения Gemini/history.html",Utf8("<html></html>")))),
            "ZIP Gemini распознан по-прежнему");
        check(Has(Zip(("ttl/30d/export_data/00000000-0000-0000-0000-000000000001/prod-grok-backend.json",
            Utf8("{\"conversations\":[]}")))),"ZIP Grok распознан по-прежнему");
        check(!Has(Zip(("readme.txt",Utf8("mapping chat_messages")),("data.json",Utf8("[{\"mapping\":{}}]")))),
            "ZIP без известных частей игнорируется");
    }

    private static async Task InspectCases(Action<bool,string> check)
    {
        var filler=new string('i',70_000);
        var gptBytes=Utf8("["+ChatGptJson("inspect-gpt",filler)+"]");
        using(var stream=new MemoryStream(gptBytes,false))
        using(var package=new ExportPackage(stream))
        {
            await package.Inspect(null,default);
            check(package.Source=="ChatGPT"&&package.Count==1,"Preflight ChatGPT после поздних полей");
        }
        var claudeBytes=Utf8("["+ClaudeJson("inspect-claude",filler)+","+EmptyClaudeJson("inspect-empty",filler)+"]");
        using(var stream=new MemoryStream(claudeBytes,false))
        using(var package=new ExportPackage(stream))
        {
            await package.Inspect(null,default);
            check(package.Source=="Claude"&&package.Count==2,"Preflight Claude после поздних полей");
        }
    }

    private static async Task WatchCache(ArchiveStore store,string root,Action<bool,string> check)
    {
        var folder=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(root)!,"detect-watch-"+Guid.NewGuid().ToString("N"))).FullName;
        var watch=new ExportWatch(store,()=>folder,TimeSpan.Zero);
        var service=new ImportService(store,new Health());
        var path=Path.Combine(folder,"late-export.json");
        var lookalike=Path.Combine(folder,"lookalike.json");
        var valid=Utf8("["+ChatGptJson("cached-one",new string('z',70_000))+"]");
        var changed=Utf8("["+ChatGptJson("cached-two",new string('z',70_000))+"]");
        var prefix="[{\"mapping\":\"chat_messages account_uuid\",\"payload\":\"";
        var suffix="\"}]";
        var foreign=Utf8(prefix+new string('f',valid.Length-prefix.Length-suffix.Length)+suffix);
        if(foreign.Length!=valid.Length||changed.Length!=valid.Length)throw new InvalidOperationException("Synthetic fixture lengths differ");
        var original=DateTime.UtcNow.AddMinutes(-5);
        await File.WriteAllBytesAsync(path,valid);
        await File.WriteAllBytesAsync(lookalike,foreign);
        File.SetLastWriteTimeUtc(path,original);
        File.SetLastWriteTimeUtc(lookalike,original);
        var pathCreation=File.GetCreationTimeUtc(path);
        var lookalikeCreation=File.GetCreationTimeUtc(lookalike);
        watch.Save(new ImportSettings([new(folder,"detect-cache")],Enabled:true));
        var initial=(await store.Imports()).Select(j=>j.GetProperty("id").GetGuid()).ToHashSet();
        async Task<Guid[]> NewIds()
        {
            var all=await store.Imports();
            return all.Where(j=>j.GetProperty("state").GetString()!="cancelled")
                .Select(j=>j.GetProperty("id").GetGuid()).Where(id=>!initial.Contains(id)).ToArray();
        }
        async Task Cancel(Guid[] ids)
        {
            foreach(var id in ids)await service.Cancel(id);
        }
        try
        {
            await watch.Scan(false,default);
            var first=await NewIds();
            check(first.Length==1,"Автообход распознал большой JSON с поздними полями");
            if(first.Length==1)
            {
                var job=(await store.Imports()).Single(j=>j.GetProperty("id").GetGuid()==first[0]);
                check(job.GetProperty("source").GetString()=="ChatGPT"&&job.GetProperty("name").GetString()==Path.GetFileName(path),
                    "Задание автообхода ссылается на распознанный JSON");
                await Cancel(first);
            }

            await File.WriteAllBytesAsync(path,changed);
            File.SetLastWriteTimeUtc(path,original);
            File.SetCreationTimeUtc(path,pathCreation);
            await watch.Scan(false,default);
            check((await NewIds()).Length==0,"Кеш ExportWatch: неизменившиеся метаданные не пересканируются");

            await File.WriteAllBytesAsync(lookalike,changed);
            File.SetLastWriteTimeUtc(lookalike,original);
            File.SetCreationTimeUtc(lookalike,lookalikeCreation);
            await watch.Scan(false,default);
            check((await NewIds()).Length==0,"Кеш ExportWatch: отрицательный результат тоже сохранён");

            File.SetLastWriteTimeUtc(lookalike,original.AddSeconds(1));
            await watch.Scan(false,default);
            var retried=await NewIds();
            check(retried.Length==1,"ExportWatch: изменившийся файл перечитан и распознан");
            if(retried.Length==1)
            {
                var job=(await store.Imports()).Single(j=>j.GetProperty("id").GetGuid()==retried[0]);
                check(job.GetProperty("source").GetString()=="ChatGPT"&&job.GetProperty("name").GetString()==Path.GetFileName(lookalike),
                    "Задание после смены метаданных относится к перечитанному файлу");
                await Cancel(retried);
            }

            // A foreign ZIP whose inner name only passes the cheap prefilter
            // must be remembered as a negative recognition result too. While
            // its bytes/metadata stay identical later auto scans do not read
            // it again and do not re-create the format warning. A changed file
            // is retried, and a manual check always retries regardless.
            int StateInt(string name)=>JsonSerializer.SerializeToElement(watch.State()).GetProperty(name).GetInt32();
            int StateProblems()=>JsonSerializer.SerializeToElement(watch.State()).GetProperty("problems").GetArrayLength();
            var foreignZip=Path.Combine(folder,"foreign-archive.zip");
            var foreignZipTime=DateTime.UtcNow.AddMinutes(-5);
            await File.WriteAllBytesAsync(foreignZip,Zip(("archive.json",Utf8("[{\"note\":\"not a chat export\"}]"))));
            File.SetLastWriteTimeUtc(foreignZip,foreignZipTime);
            await watch.Scan(false,default);
            var zipFirst=StateInt("filesTotal");
            var zipProblemsFirst=StateProblems();
            await watch.Scan(false,default);
            var zipSecond=StateInt("filesTotal");
            var zipProblemsSecond=StateProblems();
            check(zipFirst==1&&zipProblemsFirst==1&&zipSecond==0&&zipProblemsSecond==0&&(await NewIds()).Length==0,
                "Посторонний ZIP с типовым внутренним именем не перечитывается и не оставляет повторную проблему");
            File.SetLastWriteTimeUtc(foreignZip,foreignZipTime.AddSeconds(1));
            await watch.Scan(false,default);
            check(StateInt("filesTotal")==1&&StateProblems()==1,
                "Изменённый посторонний ZIP снова проверяется, а не остаётся навсегда в отрицательном кеше");

            // A storage integrity failure is not a format rejection. It must
            // be visible, must not enter the negative format cache, and the
            // unchanged valid export must import on the next automatic pass
            // after the stored blob is repaired. Manual intervention is not used.
            string? StateProblemReason()
            {
                var problems=JsonSerializer.SerializeToElement(watch.State()).GetProperty("problems");
                if(problems.GetArrayLength()==0)return null;
                var first=problems[0];
                return first.TryGetProperty("Reason",out var reason)?reason.GetString():
                    first.TryGetProperty("reason",out reason)?reason.GetString():null;
            }
            var integrityBytes=Utf8("["+ChatGptJson("cache-integrity-"+Guid.NewGuid().ToString("N"),new string('q',256))+"]");
            var integrityHash=Convert.ToHexStringLower(SHA256.HashData(integrityBytes));
            var integrityBlob=Path.Combine(store.BlobDirectory,integrityHash);
            if(File.Exists(integrityBlob))throw new InvalidOperationException("Synthetic integrity blob already exists");
            Directory.CreateDirectory(Path.GetDirectoryName(integrityBlob)!);
            await File.WriteAllBytesAsync(integrityBlob,Utf8("corrupted-stored-export"));
            var integrityFile=Path.Combine(folder,"valid-after-storage-error.json");
            var integrityTime=DateTime.UtcNow.AddMinutes(-5);
            await File.WriteAllBytesAsync(integrityFile,integrityBytes);
            File.SetLastWriteTimeUtc(integrityFile,integrityTime);
            await watch.Scan(false,default);
            var integrityFirstFiles=StateInt("filesTotal");
            var integrityReason=StateProblemReason();
            var integrityNoJob=(await NewIds()).Length==0;
            await File.WriteAllBytesAsync(integrityBlob,integrityBytes);
            await watch.Scan(false,default);
            var integritySecondFiles=StateInt("filesTotal");
            var integrityNew=await NewIds();
            check(integrityFirstFiles==1&&integrityReason=="storage"&&integrityNoJob&&
                  integritySecondFiles==1&&integrityNew.Length==1,
                "Ошибка целостности хранилища видима, не кешируется как формат; после исправления blob неизменившаяся выгрузка импортируется следующим автообходом");
            if(integrityNew.Length==1)
            {
                var recovered=(await store.Imports()).Single(j=>j.GetProperty("id").GetGuid()==integrityNew[0]);
                check(recovered.GetProperty("name").GetString()==Path.GetFileName(integrityFile)&&
                      File.ReadAllBytes(integrityBlob).SequenceEqual(integrityBytes),
                    "Восстановленный blob не перезаписан повреждёнными байтами, а импорт создан из корректного неизменившегося файла");
                await Cancel(integrityNew);
            }

            // The tray one-shot check uses the same watcher, even when
            // automatic import is off, and reports concrete outcomes.
            watch.Save(new ImportSettings([new(folder,"detect-cache")],Enabled:false));
            using var manualStop=new CancellationTokenSource();
            var manualLoop=watch.Run(manualStop.Token);
            try
            {
                var firstManual=await watch.CheckAsync();
                var secondManual=await watch.CheckAsync();
                check(firstManual.State=="new"&&firstManual.NewImports>=1,
                    "Ручная проверка загрузок при выключенном автоимпорте находит новые выгрузки");
                check(secondManual.State=="already"&&secondManual.NewImports==0&&secondManual.AlreadyImported>=1,
                    "Повторная ручная проверка сообщает, что найденные выгрузки уже импортированы");
                var emptyFolder=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(root)!,"detect-empty-"+Guid.NewGuid().ToString("N"))).FullName;
                watch.Save(new ImportSettings([new(emptyFolder,"empty")],Enabled:false));
                var emptyManual=await watch.CheckAsync();
                check(emptyManual.State=="empty","Ручная проверка пустой папки сообщает, что выгрузки не найдены");
                var missingFolder=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(root)!,"detect-missing-"+Guid.NewGuid().ToString("N"))).FullName;
                watch.Save(new ImportSettings([new(missingFolder,"missing")],Enabled:false));
                Directory.Delete(missingFolder);
                var failedManual=await watch.CheckAsync();
                check(failedManual.State=="error"&&failedManual.Reason=="folder",
                    "Ручная проверка недоступной папки возвращает причину ошибки");
            }
            finally
            {
                manualStop.Cancel();
                try{await manualLoop;}catch(OperationCanceledException){}
            }
        }
        finally
        {
            watch.Save(new ImportSettings([],Enabled:false));
        }
    }

    // Pure detection checks: no database or store required.
    internal static void Run(Action<bool,string> check)=>Detect(check);

    // Complete suite including Inspect and ExportWatch cache checks.
    internal static async Task Run(ArchiveStore store,string root,Action<bool,string> check)
    {
        Detect(check);
        await InspectCases(check);
        await WatchCache(store,root,check);
    }
}
