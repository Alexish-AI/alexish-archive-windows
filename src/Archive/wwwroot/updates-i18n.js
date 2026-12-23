// Isolated UI strings for the update-check panel. This module deliberately
// does not import or modify the shared workspace dictionaries or the existing
// localization engine. The active language comes only from
// document.documentElement.lang; unknown languages fall back to English.
export const UPDATE_LANGUAGES = ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar'];

const en = {
    updatesTitle: 'Update checks',
    folderLabel: 'Installer folder',
    folderNotChosen: 'No folder chosen yet.',
    checkNoFolder: 'Check folder for updates',
    checkNow: 'Check for updates',
    chooseFolder: 'Choose folder…',
    localCheckHint: 'The check only looks at the selected folder on this computer. No files are sent anywhere.',
    localLimits: 'Only the version in the installer name is compared. The file signature is not checked by the local check. The installer is not started: install the suitable version manually.',
    newerVersion: version => 'Found an installer for the newer version ' + version + '.',
    noNewerVersion: version => 'The latest installer in this folder is ' + version + '. The running version is the same or newer.',
    noInstallersFound: 'This folder contains no Alexish Archive installers.',
    checkFailed: 'Could not check for updates. See the journal for details.',
    scheduleTitle: 'Check schedule',
    scheduleEnable: 'Check the folder on a schedule (opt-in)',
    intervalLabel: 'Interval, hours',
    scheduleHint: 'The schedule is off by default. A scheduled check only compares the version and records the result in the journal; it downloads and installs nothing.',
    saveSchedule: 'Save schedule',
    scheduleSaved: 'Schedule saved.',
    scheduleNeedsFolder: 'Choose an installer folder first.',
    scheduleInvalidInterval: 'Enter a whole number of hours from 1 to 720.',
    scheduleError: 'Could not save the schedule. Check the folder and interval.',
    networkTitle: 'Network channel',
    networkEnable: 'Allow checks through a trusted HTTPS source',
    networkUnavailable: 'The network channel is off: no update source has been published and no trusted signing certificate is configured. No network requests are made.',
    networkHint: 'The network channel is enabled only manually through a trusted HTTPS source. Version, size, SHA-256 and the installer signature are verified before an installation is offered.',
    checking: 'Checking…'
};

const dictionaries = {
    ru: {
        updatesTitle: 'Проверки обновлений',
        folderLabel: 'Папка с установщиками',
        folderNotChosen: 'Папка ещё не выбрана.',
        checkNoFolder: 'Проверить обновления в папке',
        checkNow: 'Проверить обновления',
        chooseFolder: 'Выбрать папку…',
        localCheckHint: 'Проверка идёт только по выбранной папке на этом компьютере. Никакие файлы никуда не отправляются.',
        localLimits: 'Сравнивается только версия в имени установщика. Подпись файла при локальной проверке не проверяется. Установщик не запускается: подходящую версию нужно установить вручную.',
        newerVersion: version => 'Найден установщик новой версии ' + version + '.',
        noNewerVersion: version => 'Последний установщик в папке — ' + version + '. Текущая версия такая же или новее.',
        noInstallersFound: 'В папке нет установщиков Alexish Archive.',
        checkFailed: 'Не удалось проверить обновления. Подробности — в журнале.',
        scheduleTitle: 'Расписание проверок',
        scheduleEnable: 'Проверять папку по расписанию (добровольно)',
        intervalLabel: 'Интервал, часов',
        scheduleHint: 'По умолчанию расписание выключено. Проверка по расписанию только сравнивает версию и записывает результат в журнал; она ничего не скачивает и не устанавливает.',
        saveSchedule: 'Сохранить расписание',
        scheduleSaved: 'Расписание сохранено.',
        scheduleNeedsFolder: 'Сначала выбери папку с установщиками.',
        scheduleInvalidInterval: 'Укажи целый интервал от 1 до 720 часов.',
        scheduleError: 'Не удалось сохранить расписание. Проверь папку и интервал.',
        networkTitle: 'Сетевой канал',
        networkEnable: 'Разрешить проверку через доверенный HTTPS-источник',
        networkUnavailable: 'Сетевой канал выключен: источник обновлений не опубликован, доверенный сертификат подписи не настроен. Сетевые запросы не выполняются.',
        networkHint: 'Сетевой канал включается только вручную и только через доверенный HTTPS-источник. До предложения установки проверяются версия, размер, SHA-256 и подпись установщика.',
        checking: 'Проверяем…'
    },
    en,
    es: {
        updatesTitle: 'Comprobaciones de actualizaciones',
        folderLabel: 'Carpeta de instaladores',
        folderNotChosen: 'Aún no se ha elegido una carpeta.',
        checkNoFolder: 'Buscar actualizaciones en la carpeta',
        checkNow: 'Buscar actualizaciones',
        chooseFolder: 'Elegir carpeta…',
        localCheckHint: 'La comprobación solo mira la carpeta seleccionada en este equipo. No se envía ningún archivo a ningún sitio.',
        localLimits: 'Solo se compara la versión del nombre del instalador. La comprobación local no verifica la firma del archivo. El instalador no se inicia: instala manualmente la versión adecuada.',
        newerVersion: version => 'Se encontró un instalador de la versión más reciente ' + version + '.',
        noNewerVersion: version => 'El instalador más reciente de la carpeta es ' + version + '. La versión en ejecución es igual o más reciente.',
        noInstallersFound: 'Esta carpeta no contiene instaladores de Alexish Archive.',
        checkFailed: 'No se pudieron buscar actualizaciones. Consulta el diario para más detalles.',
        scheduleTitle: 'Programación de comprobaciones',
        scheduleEnable: 'Comprobar la carpeta según una programación (opcional)',
        intervalLabel: 'Intervalo, horas',
        scheduleHint: 'La programación está desactivada de forma predeterminada. Una comprobación programada solo compara la versión y registra el resultado en el diario; no descarga ni instala nada.',
        saveSchedule: 'Guardar programación',
        scheduleSaved: 'Programación guardada.',
        scheduleNeedsFolder: 'Elige primero una carpeta de instaladores.',
        scheduleInvalidInterval: 'Introduce un número entero de horas entre 1 y 720.',
        scheduleError: 'No se pudo guardar la programación. Comprueba la carpeta y el intervalo.',
        networkTitle: 'Canal de red',
        networkEnable: 'Permitir comprobaciones mediante una fuente HTTPS de confianza',
        networkUnavailable: 'El canal de red está desactivado: no se ha publicado ninguna fuente de actualizaciones ni se ha configurado un certificado de firma de confianza. No se realizan solicitudes de red.',
        networkHint: 'El canal de red solo se activa manualmente. Antes de ofrecer una instalación se verifican la versión, el tamaño, el SHA-256 y la firma del instalador.',
        checking: 'Comprobando…'
    },
    de: {
        updatesTitle: 'Update-Prüfungen',
        folderLabel: 'Installationsordner',
        folderNotChosen: 'Noch kein Ordner ausgewählt.',
        checkNoFolder: 'Ordner auf Updates prüfen',
        checkNow: 'Nach Updates suchen',
        chooseFolder: 'Ordner auswählen…',
        localCheckHint: 'Die Prüfung sieht nur im ausgewählten Ordner auf diesem Computer nach. Es werden keine Dateien irgendwohin gesendet.',
        localLimits: 'Verglichen wird nur die Version im Namen des Installationsprogramms. Die Dateisignatur wird bei der lokalen Prüfung nicht geprüft. Das Installationsprogramm wird nicht gestartet: Installiere die passende Version manuell.',
        newerVersion: version => 'Ein Installationsprogramm für die neuere Version ' + version + ' wurde gefunden.',
        noNewerVersion: version => 'Das neueste Installationsprogramm in diesem Ordner ist ' + version + '. Die laufende Version ist gleich oder neuer.',
        noInstallersFound: 'Dieser Ordner enthält keine Alexish-Archive-Installationsprogramme.',
        checkFailed: 'Updates konnten nicht geprüft werden. Weitere Angaben stehen im Journal.',
        scheduleTitle: 'Prüfungszeitplan',
        scheduleEnable: 'Ordner nach Zeitplan prüfen (freiwillig)',
        intervalLabel: 'Intervall, Stunden',
        scheduleHint: 'Der Zeitplan ist standardmäßig ausgeschaltet. Eine geplante Prüfung vergleicht nur die Version und schreibt das Ergebnis ins Journal; sie lädt nichts herunter und installiert nichts.',
        saveSchedule: 'Zeitplan speichern',
        scheduleSaved: 'Zeitplan gespeichert.',
        scheduleNeedsFolder: 'Wähle zuerst einen Installationsordner.',
        scheduleInvalidInterval: 'Gib eine ganze Zahl von 1 bis 720 Stunden ein.',
        scheduleError: 'Der Zeitplan konnte nicht gespeichert werden. Prüfe Ordner und Intervall.',
        networkTitle: 'Netzwerkkanal',
        networkEnable: 'Prüfungen über eine vertrauenswürdige HTTPS-Quelle erlauben',
        networkUnavailable: 'Der Netzwerkkanal ist ausgeschaltet: Es wurde keine Update-Quelle veröffentlicht und kein vertrauenswürdiges Signaturzertifikat konfiguriert. Es werden keine Netzwerkanfragen gestellt.',
        networkHint: 'Der Netzwerkkanal wird nur manuell aktiviert. Bevor eine Installation angeboten wird, werden Version, Größe, SHA-256 und Signatur des Installationsprogramms geprüft.',
        checking: 'Wird geprüft…'
    },
    fr: {
        updatesTitle: 'Vérifications des mises à jour',
        folderLabel: 'Dossier des programmes d’installation',
        folderNotChosen: 'Aucun dossier choisi pour l’instant.',
        checkNoFolder: 'Vérifier les mises à jour dans le dossier',
        checkNow: 'Rechercher des mises à jour',
        chooseFolder: 'Choisir un dossier…',
        localCheckHint: 'La vérification ne porte que sur le dossier sélectionné sur cet ordinateur. Aucun fichier n’est envoyé où que ce soit.',
        localLimits: 'Seule la version figurant dans le nom du programme d’installation est comparée. La signature du fichier n’est pas vérifiée lors de la vérification locale. Le programme d’installation n’est pas lancé : installez la version appropriée manuellement.',
        newerVersion: version => 'Un programme d’installation de la version plus récente ' + version + ' a été trouvé.',
        noNewerVersion: version => 'Le programme d’installation le plus récent de ce dossier est ' + version + '. La version en cours est identique ou plus récente.',
        noInstallersFound: 'Ce dossier ne contient aucun programme d’installation d’Alexish Archive.',
        checkFailed: 'Impossible de vérifier les mises à jour. Voir le journal pour plus de détails.',
        scheduleTitle: 'Planification des vérifications',
        scheduleEnable: 'Vérifier le dossier selon un planning (facultatif)',
        intervalLabel: 'Intervalle, heures',
        scheduleHint: 'Le planning est désactivé par défaut. Une vérification planifiée compare seulement la version et consigne le résultat dans le journal ; elle ne télécharge et n’installe rien.',
        saveSchedule: 'Enregistrer le planning',
        scheduleSaved: 'Planning enregistré.',
        scheduleNeedsFolder: 'Choisissez d’abord un dossier de programmes d’installation.',
        scheduleInvalidInterval: 'Saisissez un nombre entier d’heures compris entre 1 et 720.',
        scheduleError: 'Impossible d’enregistrer le planning. Vérifiez le dossier et l’intervalle.',
        networkTitle: 'Canal réseau',
        networkEnable: 'Autoriser les vérifications via une source HTTPS de confiance',
        networkUnavailable: 'Le canal réseau est désactivé : aucune source de mise à jour n’est publiée et aucun certificat de signature de confiance n’est configuré. Aucune requête réseau n’est effectuée.',
        networkHint: 'Le canal réseau s’active uniquement à la main. Avant qu’une installation soit proposée, la version, la taille, le SHA-256 et la signature du programme d’installation sont vérifiés.',
        checking: 'Vérification…'
    },
    'pt-BR': {
        updatesTitle: 'Verificações de atualizações',
        folderLabel: 'Pasta de instaladores',
        folderNotChosen: 'Nenhuma pasta escolhida ainda.',
        checkNoFolder: 'Verificar atualizações na pasta',
        checkNow: 'Verificar atualizações',
        chooseFolder: 'Escolher pasta…',
        localCheckHint: 'A verificação olha apenas a pasta selecionada neste computador. Nenhum arquivo é enviado para lugar algum.',
        localLimits: 'Somente a versão no nome do instalador é comparada. A assinatura do arquivo não é verificada na verificação local. O instalador não é iniciado: instale manualmente a versão adequada.',
        newerVersion: version => 'Foi encontrado um instalador da versão mais recente ' + version + '.',
        noNewerVersion: version => 'O instalador mais recente nesta pasta é ' + version + '. A versão em execução é igual ou mais recente.',
        noInstallersFound: 'Esta pasta não contém instaladores do Alexish Archive.',
        checkFailed: 'Não foi possível verificar as atualizações. Veja o diário para mais detalhes.',
        scheduleTitle: 'Agendamento das verificações',
        scheduleEnable: 'Verificar a pasta periodicamente (opcional)',
        intervalLabel: 'Intervalo, horas',
        scheduleHint: 'O agendamento fica desativado por padrão. Uma verificação agendada apenas compara a versão e registra o resultado no diário; não baixa nem instala nada.',
        saveSchedule: 'Salvar agendamento',
        scheduleSaved: 'Agendamento salvo.',
        scheduleNeedsFolder: 'Escolha primeiro uma pasta de instaladores.',
        scheduleInvalidInterval: 'Informe um número inteiro de horas entre 1 e 720.',
        scheduleError: 'Não foi possível salvar o agendamento. Verifique a pasta e o intervalo.',
        networkTitle: 'Canal de rede',
        networkEnable: 'Permitir verificações por uma fonte HTTPS confiável',
        networkUnavailable: 'O canal de rede está desativado: nenhuma fonte de atualizações foi publicada e nenhum certificado de assinatura confiável foi configurado. Nenhuma solicitação de rede é feita.',
        networkHint: 'O canal de rede só é habilitado manualmente. Antes de oferecer uma instalação, são verificados a versão, o tamanho, o SHA-256 e a assinatura do instalador.',
        checking: 'Verificando…'
    },
    'zh-CN': {
        updatesTitle: '更新检查',
        folderLabel: '安装程序文件夹',
        folderNotChosen: '尚未选择文件夹。',
        checkNoFolder: '检查文件夹中的更新',
        checkNow: '检查更新',
        chooseFolder: '选择文件夹…',
        localCheckHint: '检查只查看此计算机上选定的文件夹，不会向任何地方发送文件。',
        localLimits: '本地检查只比较安装程序文件名中的版本号，不检查文件签名；不会启动安装程序，请手动安装合适的版本。',
        newerVersion: version => '找到较新版本的安装程序 ' + version + '。',
        noNewerVersion: version => '此文件夹中最新的安装程序是 ' + version + '。当前版本相同或更新。',
        noInstallersFound: '此文件夹中没有 Alexish Archive 安装程序。',
        checkFailed: '无法检查更新。详情请查看日志。',
        scheduleTitle: '检查计划',
        scheduleEnable: '按计划检查文件夹（自愿启用）',
        intervalLabel: '间隔（小时）',
        scheduleHint: '默认关闭此计划。定时检查只比较版本并将结果写入日志，不会下载或安装任何内容。',
        saveSchedule: '保存计划',
        scheduleSaved: '计划已保存。',
        scheduleNeedsFolder: '请先选择安装程序文件夹。',
        scheduleInvalidInterval: '请输入 1 到 720 之间的整数小时数。',
        scheduleError: '无法保存计划。请检查文件夹和间隔。',
        networkTitle: '网络通道',
        networkEnable: '允许通过受信任的 HTTPS 来源检查',
        networkUnavailable: '网络通道已关闭：尚未发布更新来源，也未配置受信任的签名证书。不会发出任何网络请求。',
        networkHint: '网络通道仅可手动启用。在提供安装之前，将验证版本、大小、SHA-256 和安装程序签名。',
        checking: '正在检查…'
    },
    ja: {
        updatesTitle: 'アップデートの確認',
        folderLabel: 'インストーラーのフォルダー',
        folderNotChosen: 'フォルダーはまだ選択されていません。',
        checkNoFolder: 'フォルダー内の更新を確認',
        checkNow: '更新を確認',
        chooseFolder: 'フォルダーを選択…',
        localCheckHint: '確認はこのコンピューターで選択したフォルダーのみを調べます。ファイルはどこにも送信されません。',
        localLimits: '比較するのはインストーラー名のバージョンだけです。ローカル確認ではファイルの署名を検証しません。インストーラーは起動されません。適切なバージョンを手動でインストールしてください。',
        newerVersion: version => '新しいバージョン ' + version + ' のインストーラーが見つかりました。',
        noNewerVersion: version => 'このフォルダー内の最新のインストーラーは ' + version + ' です。実行中のバージョンは同じかそれより新しいです。',
        noInstallersFound: 'このフォルダーに Alexish Archive のインストーラーはありません。',
        checkFailed: '更新を確認できませんでした。詳細はジャーナルをご覧ください。',
        scheduleTitle: '確認スケジュール',
        scheduleEnable: 'スケジュールでフォルダーを確認する（任意）',
        intervalLabel: '間隔（時間）',
        scheduleHint: 'スケジュールは既定でオフです。定期確認はバージョンを比較して結果をジャーナルに記録するだけで、ダウンロードやインストールは行いません。',
        saveSchedule: 'スケジュールを保存',
        scheduleSaved: 'スケジュールを保存しました。',
        scheduleNeedsFolder: '先にインストーラーのフォルダーを選択してください。',
        scheduleInvalidInterval: '1 から 720 までの整数で時間を入力してください。',
        scheduleError: 'スケジュールを保存できませんでした。フォルダーと間隔を確認してください。',
        networkTitle: 'ネットワークチャネル',
        networkEnable: '信頼できる HTTPS ソース経由の確認を許可する',
        networkUnavailable: 'ネットワークチャネルはオフです。更新ソースは公開されておらず、信頼できる署名証明書も設定されていません。ネットワーク要求は行われません。',
        networkHint: 'ネットワークチャネルは手動でのみ有効になります。インストールを提示する前に、バージョン、サイズ、SHA-256、インストーラーの署名を検証します。',
        checking: '確認中…'
    },
    ko: {
        updatesTitle: '업데이트 확인',
        folderLabel: '설치 프로그램 폴더',
        folderNotChosen: '아직 선택한 폴더가 없습니다.',
        checkNoFolder: '폴더에서 업데이트 확인',
        checkNow: '업데이트 확인',
        chooseFolder: '폴더 선택…',
        localCheckHint: '확인은 이 컴퓨터에서 선택한 폴더만 살펴봅니다. 어떤 파일도 다른 곳으로 전송되지 않습니다.',
        localLimits: '설치 프로그램 이름의 버전만 비교합니다. 로컬 확인에서는 파일 서명을 검증하지 않습니다. 설치 프로그램은 실행되지 않으므로 알맞은 버전을 직접 설치하세요.',
        newerVersion: version => '새 버전 ' + version + '의 설치 프로그램을 찾았습니다.',
        noNewerVersion: version => '이 폴더의 최신 설치 프로그램은 ' + version + '입니다. 실행 중인 버전은 같거나 더 새롭습니다.',
        noInstallersFound: '이 폴더에는 Alexish Archive 설치 프로그램이 없습니다.',
        checkFailed: '업데이트를 확인하지 못했습니다. 자세한 내용은 저널을 확인하세요.',
        scheduleTitle: '확인 일정',
        scheduleEnable: '일정에 따라 폴더 확인(자발적 선택)',
        intervalLabel: '간격(시간)',
        scheduleHint: '일정은 기본적으로 꺼져 있습니다. 예약 확인은 버전 비교와 결과 기록만 하며 아무것도 다운로드하거나 설치하지 않습니다.',
        saveSchedule: '일정 저장',
        scheduleSaved: '일정이 저장되었습니다.',
        scheduleNeedsFolder: '먼저 설치 프로그램 폴더를 선택하세요.',
        scheduleInvalidInterval: '1에서 720 사이의 정수 시간을 입력하세요.',
        scheduleError: '일정을 저장하지 못했습니다. 폴더와 간격을 확인하세요.',
        networkTitle: '네트워크 채널',
        networkEnable: '신뢰할 수 있는 HTTPS 소스를 통한 확인 허용',
        networkUnavailable: '네트워크 채널이 꺼져 있습니다. 업데이트 소스가 게시되지 않았고 신뢰할 수 있는 서명 인증서도 구성되지 않았습니다. 네트워크 요청은 실행되지 않습니다.',
        networkHint: '네트워크 채널은 수동으로만 활성화됩니다. 설치를 제안하기 전에 버전, 크기, SHA-256 및 설치 프로그램 서명을 검증합니다.',
        checking: '확인 중…'
    },
    ar: {
        updatesTitle: 'فحوصات التحديثات',
        folderLabel: 'مجلد مثبّتات البرامج',
        folderNotChosen: 'لم يتم اختيار مجلد بعد.',
        checkNoFolder: 'التحقق من التحديثات في المجلد',
        checkNow: 'التحقق من التحديثات',
        chooseFolder: 'اختيار مجلد…',
        localCheckHint: 'يفحص التحقق المجلد المحدد على هذا الكمبيوتر فقط. لا تُرسل أي ملفات إلى أي مكان.',
        localLimits: 'تتم مقارنة إصدار البرنامج المثبّت في اسم الملف فقط. لا يتحقق الفحص المحلي من توقيع الملف. لا يتم تشغيل المثبّت: ثبّت الإصدار المناسب يدويًا.',
        newerVersion: version => 'تم العثور على مثبّت للإصدار الأحدث ' + version + '.',
        noNewerVersion: version => 'أحدث مثبّت في المجلد هو ' + version + '. الإصدار قيد التشغيل هو نفسه أو أحدث.',
        noInstallersFound: 'لا يحتوي هذا المجلد على مثبّتات Alexish Archive.',
        checkFailed: 'تعذّر التحقق من التحديثات. راجع السجل لمزيد من التفاصيل.',
        scheduleTitle: 'جدولة الفحوصات',
        scheduleEnable: 'فحص المجلد وفق جدول (اختياري)',
        intervalLabel: 'الفاصل الزمني، بالساعات',
        scheduleHint: 'الجدول معطّل افتراضيًا. الفحص المجدول يقارن الإصدار فقط ويسجّل النتيجة في السجل؛ لا ينزّل أو يثبّت شيئًا.',
        saveSchedule: 'حفظ الجدول',
        scheduleSaved: 'تم حفظ الجدول.',
        scheduleNeedsFolder: 'اختر مجلد المثبّتات أولًا.',
        scheduleInvalidInterval: 'أدخل عددًا صحيحًا من الساعات بين 1 و720.',
        scheduleError: 'تعذّر حفظ الجدول. تحقق من المجلد والفاصل الزمني.',
        networkTitle: 'قناة الشبكة',
        networkEnable: 'السماح بالفحص عبر مصدر HTTPS موثوق',
        networkUnavailable: 'قناة الشبكة معطّلة: لم يُنشر أي مصدر للتحديثات ولم تُضبط أي شهادة توقيع موثوقة. لا تُرسل أي طلبات شبكة.',
        networkHint: 'لا تُفعّل قناة الشبكة إلا يدويًا. يتم التحقق من الإصدار والحجم وSHA-256 وتوقيع المثبّت قبل عرض التثبيت.',
        checking: 'جارٍ التحقق…'
    }
};

function normalizeLanguage(lang) {
    const raw = String(lang ?? '').trim().replace(/_/g, '-').toLowerCase();
    if (!raw) return 'en';
    const exact = UPDATE_LANGUAGES.find(code => code.toLowerCase() === raw);
    if (exact) return exact;
    if (raw === 'pt' || raw.startsWith('pt-')) return 'pt-BR';
    if (raw === 'zh' || raw.startsWith('zh-')) return 'zh-CN';
    const base = raw.split('-')[0];
    return UPDATE_LANGUAGES.find(code => code.toLowerCase() === base) || 'en';
}

function activeLanguage() {
    return typeof document !== 'undefined' && document.documentElement ? document.documentElement.lang : '';
}

export function updateLanguage(lang) {
    return normalizeLanguage(lang === undefined ? activeLanguage() : lang);
}

export function updateStrings(lang) {
    const selected = normalizeLanguage(lang === undefined ? activeLanguage() : lang);
    const primary = dictionaries[selected] || {};
    const result = {};
    for (const key of Object.keys(en)) {
        const candidate = primary[key];
        const chosen = typeof candidate === typeof en[key] ? candidate : en[key];
        result[key] = typeof en[key] === 'function' ? (...args) => chosen(...args) : chosen;
    }
    return result;
}

export function updateDirection(lang) {
    return normalizeLanguage(lang === undefined ? activeLanguage() : lang) === 'ar' ? 'rtl' : 'ltr';
}
