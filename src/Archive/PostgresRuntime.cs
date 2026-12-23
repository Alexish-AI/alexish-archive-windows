using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Npgsql;

namespace Alexish.Archive;

public sealed class PostgresRuntime(string root, string binaries, Settings settings, Secrets secrets) : IAsyncDisposable
{
    private readonly string cluster = Path.Combine(root, "database");
    private bool started;
    public string Connection(string kind,string database="alexish_archive") => new NpgsqlConnectionStringBuilder
    {
        Host = "127.0.0.1", Port = settings.DatabasePort, Database = database,
        Username = "archive_" + kind, Password = kind switch { "human" => secrets.Human, "collector" => secrets.Collector, "agent" => secrets.Agent, _ => secrets.Admin },
        Timeout = 5, CommandTimeout = 60, Pooling = true, IncludeErrorDetail = false
    }.ConnectionString;
    private string AdminConnection(string database = "postgres") => new NpgsqlConnectionStringBuilder
    { Host = "127.0.0.1", Port = settings.DatabasePort, Database = database, Username = "postgres", Password = secrets.Admin, Timeout = 5 }.ConnectionString;
    internal const int CurrentSchema=36;
    internal Func<NpgsqlConnection,int,Task>? BeforeMigration {get;init;}
    internal Func<NpgsqlConnection,Task>? AfterMigration {get;init;}
    internal Action<int>? Applying {get;init;}
    internal bool ResumeOrphan {get;init;}
    internal bool RequireCurrent {get;init;}
    // Test-only checkpoint; production always uses CurrentSchema.
    internal int? SchemaCeiling {get;init;}

    public async Task Start(string? restore = null,bool requireExisting=false)
    {
        BackupManifest? backup=null;
        if(File.Exists(Path.Combine(cluster,"PG_VERSION")) && File.ReadAllText(Path.Combine(cluster,"PG_VERSION")).Trim()!="18")
            throw new InvalidDataException("Требуется совместимый кластер PostgreSQL 18.");
        if(restore is not null)
        {
            if(Directory.Exists(cluster))throw new InvalidOperationException("Восстановление разрешено только в новый каталог данных");
            backup=await BackupManifest.Read(restore);
            await backup.Verify(restore);
        }
        if (!File.Exists(Path.Combine(binaries, "pg_ctl.exe"))) throw new FileNotFoundException("Встроенная PostgreSQL не найдена", binaries);
        if (!File.Exists(Path.Combine(cluster, "PG_VERSION")))
        {
            if(requireExisting)throw new InvalidDataException("Папка не содержит PostgreSQL архива.");
            if (Directory.Exists(cluster) && Directory.EnumerateFileSystemEntries(cluster).Any()) throw new InvalidDataException("Непустой каталог базы не инициализируется заново");
            GuardedFiles.EnsureDirectory(cluster,"инициализация базы архива");
            var pw = Path.Combine(root, ".init-password");
            try
            {
                GuardedFiles.WriteAllText(pw,secrets.Admin+"\n","временный пароль инициализации");
                await Run("initdb.exe", ["-D", cluster, "-U", "postgres", "--pwfile=" + pw, "--auth=scram-sha-256", "--encoding=UTF8", "--locale-provider=builtin", "--builtin-locale=PG_UNICODE_FAST"]);
            }
            finally { _=GuardedFiles.TryDelete(pw,"удаление временного пароля инициализации"); }
        }
        var running=(await Run("pg_ctl.exe",["status","-D",cluster],false)).Code==0;
        if(requireExisting && running && !ResumeOrphan)throw new InvalidOperationException("Выбранная база PostgreSQL уже запущена.");
        if(running && ResumeOrphan)
        {
            // Recover even if the recorder died between pg_ctl start and the
            // first settings save. Identity is verified below before use.
            if(!int.TryParse(File.ReadLines(Path.Combine(cluster,"postmaster.pid")).ElementAtOrDefault(3),out var port)
                ||port is <1 or >65535)throw new InvalidDataException("Проверь состояние PostgreSQL.");
            settings.DatabasePort=port;
        }
        if (!running)
        {
            if (requireExisting || settings.DatabasePort == 0 || !IsFree(settings.DatabasePort))
            {
                settings.DatabasePort = FreePort();
                if(!requireExisting)settings.Save(root);
            }
            started = true;
            await Run("pg_ctl.exe", ["start", "-D", cluster, "-l", Path.Combine(root, "postgres.log"), "-w", "-t", "30", "-o", $"-h 127.0.0.1 -p {settings.DatabasePort}"]);
        }
        // Never stop a running server we have not authenticated and matched.
        await using var admin = new NpgsqlConnection(AdminConnection());
        try { await admin.OpenAsync(); }
        catch (PostgresException error) when (error.SqlState == "28P01")
        {
            throw new InvalidDataException("Не удалось войти в PostgreSQL под postgres с сохранённым паролем. Автоматическое восстановление паролей и временное ослабление аутентификации отключены. Проверь настройки, восстанови доступ к БД или настройки из резервной копии.");
        }
        var actual=(string?)await new NpgsqlCommand("SELECT encode(pg_catalog.textsend(current_setting('data_directory')),'hex')",admin).ExecuteScalarAsync();
        if(!PostgresPath.Matches(actual,Deployment.Normal(cluster)))
        {
            started=false;
            throw new InvalidDataException("Путь работающей PostgreSQL не совпадает с хранилищем.");
        }
        started=true;
        await using (var exists = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname='alexish_archive'", admin))
            if (await exists.ExecuteScalarAsync() is null)
            {
                if(requireExisting)throw new InvalidDataException("В папке отсутствует база архива.");
                await new NpgsqlCommand("CREATE DATABASE alexish_archive", admin).ExecuteNonQueryAsync();
            }
        foreach (var role in new[] { ("human", secrets.Human), ("collector", secrets.Collector), ("agent", secrets.Agent) })
        {
            var name = "archive_" + role.Item1;
            await using var check = new NpgsqlCommand("SELECT 1 FROM pg_roles WHERE rolname=$1", admin); check.Parameters.AddWithValue(name);
            if (await check.ExecuteScalarAsync() is null)
            {
                if(requireExisting)throw new InvalidDataException("В базе отсутствует роль архива.");
                await new NpgsqlCommand($"CREATE ROLE {name} LOGIN PASSWORD '{role.Item2}' NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOBYPASSRLS", admin).ExecuteNonQueryAsync();
            }
            // An existing role password is never rewritten automatically.
            // If it no longer matches the settings, startup diagnostics below
            // report the affected role instead of weakening authentication.
        }
        foreach (var kind in new[] { "human", "collector", "agent" })
        {
            await using var probe = new NpgsqlConnection(Connection(kind));
            try { await probe.OpenAsync(); }
            catch (PostgresException error) when (error.SqlState == "28P01")
            {
                throw new InvalidDataException($"Пароль роли archive_{kind} не совпадает с сохранёнными настройками. Автоматическое восстановление паролей отключено. Восстанови доступ владельца БД или настройки архива из резервной копии.");
            }
        }
        if(restore is not null && backup is not null)
        {
            await using var dump=File.OpenRead(Path.Combine(restore,backup.Database.File));
            await backup.Database.Verify(restore);
            await Run("pg_restore.exe",["-h","127.0.0.1","-p",settings.DatabasePort.ToString(),"-U","postgres","-d","alexish_archive","--exit-on-error","--no-owner",Path.Combine(restore,"archive.dump")],true,new(){["PGPASSWORD"]=secrets.Admin});
            GuardedFiles.EnsureDirectory(Path.Combine(root,"blobs"),"восстановление файлов архива");
            foreach(var file in backup.Files)
            {
                GuardedFiles.CopyFileNew(Path.Combine(restore,file.File),Path.Combine(root,file.File),"восстановление файлов архива");
                await file.Verify(root);
            }
            if(backup.Workspace is { } workspace)
            {
                GuardedFiles.CopyFileNew(Path.Combine(restore,workspace.File),Path.Combine(root,workspace.File),"восстановление файлов архива");
                await workspace.Verify(root);
            }
        }
        await using var db = new NpgsqlConnection(AdminConnection("alexish_archive")); await db.OpenAsync();
        var hasLedger=(bool)(await new NpgsqlCommand("SELECT to_regclass('public.archive_migrations') IS NOT NULL",db).ExecuteScalarAsync())!;
        if(!hasLedger&&(requireExisting||RequireCurrent))throw new InvalidDataException("Нет журнала миграций.");
        int version=0;
        if(hasLedger)
        {
            await using var applied=await new NpgsqlCommand("SELECT version,hash FROM public.archive_migrations ORDER BY version",db).ExecuteReaderAsync();
            while(await applied.ReadAsync())
            {
                version++;
                if(applied.GetInt32(0)!=version || version>CurrentSchema)
                    throw new InvalidDataException("Версия архива несовместима с приложением.");
                var name=version==1?"Schema.sql":$"Migration{version}.sql";
                using var input=typeof(PostgresRuntime).Assembly.GetManifestResourceStream("Alexish.Archive."+name)!;
                using var file=new StreamReader(input);
                if(Ids.Hash(await file.ReadToEndAsync())!=applied.GetString(1))
                    throw new InvalidDataException("Схема версии "+version+" изменилась. Журнал миграций не совпадает.");
            }
        }
        if(RequireCurrent && version!=CurrentSchema)
            throw new InvalidDataException("Для перехода на новую схему используй установщик. Исходная база сохранена.");
        if(BeforeMigration!=null)await BeforeMigration(db,version);
        await using var tx = await db.BeginTransactionAsync();
        await new NpgsqlCommand("CREATE TABLE IF NOT EXISTS public.archive_migrations(version integer PRIMARY KEY, hash text NOT NULL, applied_at timestamptz NOT NULL DEFAULT now())", db, tx).ExecuteNonQueryAsync();
        foreach(var migration in new[]{(1,"Schema.sql"),(2,"Migration2.sql"),(3,"Migration3.sql"),(4,"Migration4.sql"),(5,"Migration5.sql"),(6,"Migration6.sql"),(7,"Migration7.sql"),(8,"Migration8.sql"),(9,"Migration9.sql"),(10,"Migration10.sql"),(11,"Migration11.sql"),(12,"Migration12.sql"),(13,"Migration13.sql"),(14,"Migration14.sql"),(15,"Migration15.sql"),(16,"Migration16.sql"),(17,"Migration17.sql"),(18,"Migration18.sql"),(19,"Migration19.sql"),(20,"Migration20.sql"),(21,"Migration21.sql"),(22,"Migration22.sql"),(23,"Migration23.sql"),(24,"Migration24.sql"),(25,"Migration25.sql"),(26,"Migration26.sql"),(27,"Migration27.sql"),(28,"Migration28.sql"),(29,"Migration29.sql"),(30,"Migration30.sql"),(31,"Migration31.sql"),(32,"Migration32.sql"),(33,"Migration33.sql"),(34,"Migration34.sql"),(35,"Migration35.sql"),(36,"Migration36.sql")})
        {
        if(migration.Item1>(SchemaCeiling??CurrentSchema))break;
        using var stream = typeof(PostgresRuntime).Assembly.GetManifestResourceStream("Alexish.Archive."+migration.Item2) ?? throw new InvalidDataException("Схема не найдена");
        using var reader = new StreamReader(stream); var sql = await reader.ReadToEndAsync(); var hash = Ids.Hash(sql);
        var installed = await new NpgsqlCommand("SELECT hash FROM public.archive_migrations WHERE version="+migration.Item1, db, tx).ExecuteScalarAsync();
        if (installed is null)
        {
            Applying?.Invoke(migration.Item1);
            await new NpgsqlCommand(sql, db, tx){CommandTimeout=migration.Item1 >= 24 ? 3600 : 600}.ExecuteNonQueryAsync();
            await using var record = new NpgsqlCommand("INSERT INTO public.archive_migrations VALUES("+migration.Item1+",$1,now())", db, tx); record.Parameters.AddWithValue(hash); await record.ExecuteNonQueryAsync();
        }
        else if ((string)installed != hash) throw new InvalidDataException("Схема версии "+migration.Item1+" изменилась. Нужна новая миграция; существующая база не перезаписывается.");
        }
        await tx.CommitAsync();
        if(AfterMigration!=null)await AfterMigration(db);
        if(restore is not null)
        {
            await new NpgsqlCommand("UPDATE archive.profiles SET enabled=false; UPDATE archive.import_runs SET handling='leave',discovery=NULL",db).ExecuteNonQueryAsync();
            // Portable backups have no model connections or confirmation for a future endpoint.
            await new NpgsqlCommand("UPDATE archive.model_schedules SET enabled=false,status='review'; UPDATE archive.model_jobs SET state='paused',error='Для задачи нужно подтвердить область доступа заново.' WHERE state IN ('queued','running')",db).ExecuteNonQueryAsync();
            if(backup is not null)
                await Backups.ApplyPortableSettings(settings,restore,backup,root);
        }
        // The installer must be able to recognize an already migrated modern
        // archive without copying it again. A missing or older marker forces
        // the safe Upgrade.Prepare path (copy, migrate, verify, switch).
        GuardedFiles.WriteAllText(Path.Combine(root,"schema.version"),(SchemaCeiling??CurrentSchema).ToString(),"запись версии схемы");
    }
    public async Task BackupDatabase(string file)
    {
        var env = new Dictionary<string, string> { ["PGPASSWORD"] = secrets.Admin };
        await Run("pg_dump.exe", ["-h", "127.0.0.1", "-p", settings.DatabasePort.ToString(), "-U", "postgres", "-d", "alexish_archive", "-Fc", "-f", file], true, env);
    }
    public async ValueTask DisposeAsync()
    {
        if (started) await Run("pg_ctl.exe", ["stop", "-D", cluster, "-m", "fast", "-w", "-t", "30"], false);
    }
    internal async Task StopVerified()
    {
        if(started)await Run("pg_ctl.exe",["stop","-D",cluster,"-m","fast","-w","-t","30"]);
        if((await Run("pg_ctl.exe",["status","-D",cluster],false)).Code!=3 || File.Exists(Path.Combine(cluster,"postmaster.pid")))
            throw new InvalidOperationException("Не удалось подтвердить остановку PostgreSQL. Переключение отменено.");
        started=false;
    }
    private async Task<(int Code, string Output)> Run(string exe, string[] args, bool required = true, Dictionary<string, string>? env = null)
    {
        var toolFolder=PostgresPath.ForTool(binaries);
        var si = new ProcessStartInfo(Path.Combine(toolFolder, exe)) { WorkingDirectory=toolFolder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach(var key in si.Environment.Keys.Where(k=>k.StartsWith("PG",StringComparison.OrdinalIgnoreCase)).ToArray())si.Environment.Remove(key);
        si.Environment["PGCONNECT_TIMEOUT"]="10";
        si.Environment["PGSSLMODE"]="disable";
        si.Environment["PGGSSENCMODE"]="disable";
        foreach (var a in args)
            si.ArgumentList.Add(a.StartsWith("--pwfile=",StringComparison.Ordinal)?"--pwfile="+PostgresPath.ForTool(a[9..]):
                Path.IsPathFullyQualified(a)?PostgresPath.ForTool(a):a);
        if (env is not null) foreach (var (k,v) in env) si.Environment[k] = v;
        using var p = Process.Start(si) ?? throw new IOException("Не удалось запустить PostgreSQL");
        var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
        // Large backups and restores legitimately outlive a service startup timeout.
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(exe is "pg_dump.exe" or "pg_restore.exe" ? 30 : 2)); await p.WaitForExitAsync(timeout.Token);
        // pg_ctl can leave inherited pipe handles in the server. Its exit status is authoritative;
        // do not wait for those pipes until the whole database shuts down.
        try { await Task.WhenAll(stdout,stderr).WaitAsync(TimeSpan.FromSeconds(2)); } catch(TimeoutException) { }
        var output = (stdout.IsCompletedSuccessfully ? stdout.Result : "") + (stderr.IsCompletedSuccessfully ? stderr.Result : "");
        if (required && p.ExitCode != 0) throw new IOException(exe + ": " + output);
        return (p.ExitCode, output);
    }
    public static int FreePort() { var s = new TcpListener(IPAddress.Loopback, 0); s.Start(); var port = ((IPEndPoint)s.LocalEndpoint).Port; s.Stop(); return port; }
    private static bool IsFree(int port) { try { var s = new TcpListener(IPAddress.Loopback, port); s.Start(); s.Stop(); return true; } catch (SocketException) { return false; } }
}
