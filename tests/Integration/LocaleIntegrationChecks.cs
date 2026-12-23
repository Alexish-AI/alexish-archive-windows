using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alexish.Archive;

namespace Integration;

// Browser-free checks for the shared ten-language contract, /api/language
// normalization payloads, native/webserver agreement and persistence through
// settings reload, portable backup transfer and an unknown future selection.
internal static class LocaleIntegrationChecks
{
    private static readonly string[] Codes=["ru","en","es","de","fr","pt-BR","zh-CN","ja","ko","ar"];

    private static string Hash(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static async Task Run(string? scratchRoot,Action<bool,string> check)
    {
        var parent=Path.GetFullPath(scratchRoot??Path.GetTempPath());
        Directory.CreateDirectory(parent);
        var work=Path.Combine(parent,"locale-checks-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            check(InterfaceLanguages.Supported.SequenceEqual(Codes)&&NativeText.Supported.SequenceEqual(Codes)&&
                  Codes.All(code=>InterfaceLanguages.Canonical(code)==code)&&
                  Codes.All(code=>NativeText.TryNormalize(code)==code),
                  "интерфейс, native и веб используют один список десяти канонических кодов");
            check(InterfaceLanguages.Canonical("ru-RU")=="ru"&&InterfaceLanguages.Canonical("en_US")=="en"&&
                  InterfaceLanguages.Canonical("es-419")=="es"&&InterfaceLanguages.Canonical("de-AT")=="de"&&
                  InterfaceLanguages.Canonical("fr-CA")=="fr"&&InterfaceLanguages.Canonical("pt-br")=="pt-BR"&&
                  InterfaceLanguages.Canonical("pt-PT")=="pt-BR"&&InterfaceLanguages.Canonical("zh_CN")=="zh-CN"&&
                  InterfaceLanguages.Canonical("zh-Hans-CN")=="zh-CN"&&InterfaceLanguages.Canonical("zh-SG")=="zh-CN"&&
                  InterfaceLanguages.Canonical("ja-JP")=="ja"&&InterfaceLanguages.Canonical("ko-KR")=="ko"&&
                  InterfaceLanguages.Canonical("ar-EG")=="ar"&&InterfaceLanguages.Canonical(" it ") is null&&
                  InterfaceLanguages.Canonical("zh-TW") is null&&InterfaceLanguages.Canonical("zh-Hant") is null&&
                  InterfaceLanguages.Canonical("") is null&&InterfaceLanguages.Canonical(null) is null,
                  "алиасы веб и native нормализуются одинаково; Traditional Chinese и неизвестные теги не принимаются");
            check(NativeText.TryNormalize("pt-PT")=="pt-BR"&&NativeText.TryNormalize("zh-TW") is null&&
                  NativeText.Normalize("it")=="en"&&NativeText.IsRtl("ar-EG")&&!NativeText.IsRtl("he")&&
                  NativeText.Language(new Settings{Language="es"})=="es"&&
                  NativeText.Language(new Settings{Language="pt-BR"})=="pt-BR"&&
                  NativeText.Language(new Settings{Language="ar-EG"})=="ar"&&
                  NativeText.Language(new Settings{Language="xx-YY"})=="en",
                  "NativeText принимает все десять языков, а неизвестный выбор переводит на эффективный английский");

            var es=InterfaceLanguages.Describe("es-MX");
            var ar=InterfaceLanguages.Describe("ar-EG");
            var unknown=InterfaceLanguages.Describe("xx-YY");
            var empty=InterfaceLanguages.Describe("");
            check(JsonSerializer.Serialize(es)==JsonSerializer.Serialize(new{language="es",effective="es",direction="ltr",supported=true})&&
                  JsonSerializer.Serialize(ar)==JsonSerializer.Serialize(new{language="ar",effective="ar",direction="rtl",supported=true})&&
                  JsonSerializer.Serialize(unknown)==JsonSerializer.Serialize(new{language="xx-YY",effective="en",direction="ltr",supported=false})&&
                  JsonSerializer.Serialize(empty)==JsonSerializer.Serialize(new{language="ru",effective="ru",direction="ltr",supported=true}),
                  "GET /api/language: выбранный язык сохраняется, effective/direction/supported согласованы для всех случаев");
            check(InterfaceLanguages.NormalizeStored(" pt_BR ")=="pt-BR"&&
                  InterfaceLanguages.NormalizeStored("  Future-Locale ")=="Future-Locale"&&
                  InterfaceLanguages.NormalizeStored(null)=="ru"&&
                  InterfaceLanguages.Effective("Future-Locale")=="en",
                  "сохранённый выбор не теряется: известный алиас канонизируется, будущий тег остаётся дословно");
            check(NativeText.Get("pt-BR","Настройки","Settings")==NativeText.Catalog("pt-BR")["Settings"]&&
                  NativeText.Get("es","Настройки","Settings")==NativeText.Catalog("es")["Settings"]&&
                  NativeText.Error("de","Укажи период от 1 до 720 часов или 0 для ручного резервирования.","fallback")==
                      NativeText.Catalog("de")["Enter 1 to 720 hours, or 0 for manual backups."],
                  "native-каталоги работают для всех добавленных кодов, включая серверные сообщения");

            // Legacy/alias settings are normalized on load; an unknown future
            // selection survives save, unrelated updates and a copied root.
            var aliasRoot=Path.Combine(work,"alias");
            Directory.CreateDirectory(aliasRoot);
            File.WriteAllText(Path.Combine(aliasRoot,"settings.json"),
                "{\"format\":1,\"language\":\"pt-br\",\"notifyProblems\":false}");
            var alias=Settings.Load(aliasRoot);
            check(alias.Language=="pt-BR"&&!alias.NotifyProblems,
                  "переоткрытие старого settings.json канонизирует алиас языка, не меняя остальные поля");
            alias.Save(aliasRoot);
            check(Settings.Load(aliasRoot).Language=="pt-BR",
                  "сохранённый канонический язык читается после повторного открытия");

            var unknownRoot=Path.Combine(work,"unknown");
            Directory.CreateDirectory(unknownRoot);
            File.WriteAllText(Path.Combine(unknownRoot,"settings.json"),
                "{\"format\":1,\"language\":\"xx-YY\",\"notifyProblems\":false,\"backupIntervalHours\":12}");
            var preserved=Settings.Load(unknownRoot);
            var clone=SettingsPersistence.Clone(preserved);
            check(preserved.Language=="xx-YY"&&clone.Language=="xx-YY"&&InterfaceLanguages.Effective(preserved.Language)=="en",
                  "неизвестный будущий язык остаётся в памяти и в клоне настроек с английским резервом");
            SettingsPersistence.Update(preserved,unknownRoot,candidate=>candidate.NotifyProblems=true);
            check(preserved.Language=="xx-YY"&&preserved.NotifyProblems,
                  "обновление другого раздела настроек не перезаписывает выбранный язык");
            preserved.Save(unknownRoot);
            var unknownDisk=Settings.Load(unknownRoot);
            var movedRoot=Path.Combine(work,"moved");
            Directory.CreateDirectory(movedRoot);
            File.Copy(Path.Combine(unknownRoot,"settings.json"),Path.Combine(movedRoot,"settings.json"));
            var moved=Settings.Load(movedRoot);
            check(unknownDisk.Language=="xx-YY"&&moved.Language=="xx-YY"&&unknownDisk.BackupIntervalHours==12&&
                  moved.BackupIntervalHours==12&&InterfaceLanguages.Describe(moved.Language).GetType().GetProperty("effective") is not null,
                  "перенос settings.json в другую папку и переоткрытие сохраняют язык и прежние настройки");

            // PUT /api/language validation: every canonical code is accepted;
            // recognized aliases are stored canonically; unsupported tags are
            // rejected by the same InterfaceLanguages.Canonical call as Program.cs.
            var accepted=Codes.Select(code=>InterfaceLanguages.Canonical(code)).ToArray();
            check(accepted.SequenceEqual(Codes)&&InterfaceLanguages.Canonical("pt_br")=="pt-BR"&&
                  InterfaceLanguages.Canonical("zh_Hans")=="zh-CN"&&InterfaceLanguages.Canonical("es-419")=="es"&&
                  InterfaceLanguages.Canonical("xx-YY") is null&&InterfaceLanguages.Canonical("it") is null&&
                  InterfaceLanguages.Canonical("zh-TW") is null&&InterfaceLanguages.Canonical(null) is null,
                  "серверная валидация PUT /api/language принимает десять канонических кодов и алиасы, отклоняя неподдерживаемые");

            // Portable backup transfer carries the language and normalizes it
            // on restore; unknown future selections are preserved verbatim.
            foreach(var language in new[]{"ar","pt-BR","zh-CN","xx-YY"})
            {
                var sourceRoot=Path.Combine(work,"source-"+language);
                var source=Settings.Load(sourceRoot);
                source.Language=InterfaceLanguages.Canonical(language)??language;
                source.BackupIntervalHours=12;
                source.Save(sourceRoot);
                var backupDir=Path.Combine(work,"backup-"+language);
                Directory.CreateDirectory(backupDir);
                var portable=Backups.PortableSettings(source);
                File.WriteAllBytes(Path.Combine(backupDir,"settings-portable.json"),portable);
                var manifest=new BackupManifest(1,DateTimeOffset.UtcNow,
                    new BackupFile("archive.dump",new string('a',64),1),[],null,null,false,
                    new BackupFile("settings-portable.json",Hash(portable),portable.Length));
                var targetRoot=Path.Combine(work,"target-"+language);
                var target=Settings.Load(targetRoot);
                await Backups.ApplyPortableSettings(target,backupDir,manifest,targetRoot);
                var reopened=Settings.Load(targetRoot);
                var expected=InterfaceLanguages.NormalizeStored(language);
                check(reopened.Language==expected&&reopened.BackupIntervalHours==12,
                    $"переносимые настройки и переоткрытие сохраняют язык {language} в каноническом виде");
            }
        }
        finally
        {
            try{if(Directory.Exists(work))Directory.Delete(work,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
