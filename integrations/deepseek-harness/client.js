window.__ModuleLoader__.load({
  id: 'alexish-archive-dsh',
  factory(require) {
    const React = require('react')
    const h = React.createElement
    const { useCallback, useEffect, useState } = React

    const ENTRY_ID = 'alexish-archive'
    const NS = 'alexishArchive'
    const STATUS_ROUTE = 'api/alexish-archive/status'
    const ACTION_ROUTE = 'api/alexish-archive/action'
    const KNOWN_REASONS = new Set([
      'missing_url', 'missing_token', 'invalid_url', 'unauthorized', 'collection_missing',
      'network', 'attachment_read', 'state_invalid', 'archive_error', 'not_configured', 'error',
      'missing_executable', 'missing_read_token', 'missing_write_token', 'read_failed', 'write_failed',
      'token_store_invalid', 'token_store_unreadable', 'token_store_unsupported', 'token_store_unavailable',
      'token_store_failed', 'token_store_timeout', 'legacy_cleanup_failed',
      'legacy_fallback_remaining', 'unknown_token',
    ])

    const en = {
      title: 'Alexish Archive',
      intro: 'Saves DeepSeek Harness sessions to a local Alexish Archive and connects its archive search and long-term memory tools through MCP.',
      statusTitle: 'Status',
      statusDisabled: 'Automatic sync is off',
      statusNotConfigured: 'Not configured',
      statusIdle: 'Ready',
      statusSyncing: 'Saving…',
      statusError: 'Needs attention',
      lastSuccess: 'Last sync',
      never: 'Never',
      pending: 'Pending sessions',
      scanProgress: 'Scanning',
      currentSession: 'Current session',
      mcpTitle: 'Archive search and memory (MCP)',
      mcpUnavailable: 'The MCP manager is not available in this DSH profile.',
      mcpConnected: 'Connected',
      mcpWaitingCredentials: 'Waiting for the read token',
      mcpConnecting: 'Connecting',
      mcpNotRegistered: 'Not connected',
      mcpFailed: 'Connection failed',
      mcpTools: 'Available tools',
      mcpHint: 'The existing Alexish Archive MCP bridge is registered automatically. Search, chats, projects, libraries and memory remain limited by the archive connection profile.',
      mcpNeedReadToken: 'Set the read token to enable archive search and memory tools.',
      connectionTitle: 'Connection',
      archiveUrl: 'Archive address',
      archiveUrlHint: 'Local address shown by Alexish Archive, for example http://127.0.0.1:52800',
      executable: 'Archive executable',
      executableHint: 'Path to Alexish.Archive.exe, used by the MCP bridge.',
      account: 'Account label',
      accountHint: 'Separates this Harness profile’s sessions inside the archive.',
      includeSubagents: 'Save subagent sessions',
      includeSubagentsHint: 'Also import sessions that Harness runs for delegated work.',
      save: 'Save',
      saving: 'Saving…',
      saved: 'Saved.',
      saveFailed: 'The settings could not be saved.',
      loading: 'Loading settings…',
      unavailable: 'The Alexish Archive plugin settings are not available yet.',
      detect: 'Detect',
      detecting: 'Detecting…',
      detectFound: 'Found the local archive.',
      detectNotFound: 'Could not find the local archive. Enter the address and executable path manually.',
      tokenTitle: 'Access tokens',
      tokenIntro: 'Create two separate Alexish Archive connections: a collector for writing sessions and an agent for reading through MCP.',
      readToken: 'Read token',
      writeToken: 'Write token',
      tokenConfigured: 'Configured',
      tokenNotConfigured: 'Not configured',
      tokenPlaceholder: 'Paste a new token',
      remove: 'Remove',
      tokenSaved: 'Tokens saved.',
      tokenCleared: 'Token removed.',
      tokenSaveFailed: 'The token could not be saved.',
      tokenDescription: 'The read token is used by the MCP bridge. The write token is used only to save Harness sessions into the archive.',
      testTitle: 'Check the connection',
      test: 'Test connection',
      testing: 'Testing…',
      testWrite: 'Write connection',
      testRead: 'Read connection',
      testExecutable: 'Archive executable',
      testCollection: 'DeepSeek Harness collection',
      ok: 'OK',
      failed: 'Failed',
      syncTitle: 'Session synchronization',
      autoSync: 'Automatic sync',
      autoSyncHint: 'Store committed messages, tool activity, technical events and attachments automatically.',
      reconcileMinutes: 'Full history check',
      reconcileMinutesHint: 'Minutes between history reconciliation checks. The archive verifies its server-side checkpoint and asks only for missing or changed records; this heals a restored or rolled-back archive at the same address.',
      reconcileInvalid: 'Full history check must be between 1 and 10080 minutes.',
      syncNow: 'Import and sync now',
      syncAccepted: 'Synchronization started.',
      syncNotConfigured: 'Configure the connection and tokens first.',
      setupTitle: 'Setup',
      setup1: 'In Alexish Archive open Settings → Data and connections → Connections.',
      setup2: 'Create a collector connection and grant it write access to the DeepSeek Harness collection. Paste its token into Write token.',
      setup3: 'Create an agent connection and grant it the collections, projects and libraries the model may read. Paste its token into Read token. Grant read access to DeepSeek Harness too if the model should search its own saved sessions.',
      setup4: 'Start the archive, save this page, then choose Test connection. Existing sessions import automatically.',
      setupNote: 'The address and executable can usually be detected from the installed application. Tokens are encrypted for this Windows user with DPAPI and are not written to the plugin configuration.',
      tokenSecurity: 'Tokens are encrypted with Windows DPAPI for the current Windows user. A removed token leaves a durable revocation marker, so it is not re-imported from old DSH files or environment variables. A process running as the same user can still decrypt the file, so keep the archive data directory and this DSH profile out of agent file access.',
      tokenStoreError: 'Secure token storage needs attention',
      reason_missing_url: 'Set the archive address.',
      reason_missing_token: 'Set the write token.',
      reason_invalid_url: 'Use the local http://127.0.0.1:<port> address shown by Alexish Archive.',
      reason_unauthorized: 'The archive rejected the connection token.',
      reason_collection_missing: 'The DeepSeek Harness collection is unavailable. Restart Alexish Archive and grant write access to it.',
      reason_network: 'Alexish Archive is unreachable. Start it and try again.',
      reason_attachment_read: 'A saved attachment could not be read from Harness.',
      reason_state_invalid: 'The local sync position was reset; history will be checked again.',
      reason_archive_error: 'Alexish Archive could not complete the request.',
      reason_not_configured: 'Configure the connection and tokens first.',
      reason_error: 'Synchronization failed.',
      reason_missing_executable: 'The archive executable is missing or invalid.',
      reason_missing_read_token: 'Set the read token for MCP.',
      reason_missing_write_token: 'Set the write token for session synchronization.',
      reason_read_failed: 'The archive rejected the read connection.',
      reason_write_failed: 'The archive rejected the write connection.',
      reason_token_store_invalid: 'The secure token file is invalid.',
      reason_token_store_unreadable: 'The secure token file could not be decrypted.',
      reason_token_store_unsupported: 'Secure token storage is only available on Windows.',
      reason_token_store_unavailable: 'Windows PowerShell is unavailable for DPAPI.',
      reason_token_store_failed: 'Windows DPAPI could not protect the token.',
      reason_token_store_timeout: 'Windows DPAPI did not answer in time.',
      reason_legacy_cleanup_failed: 'The old DSH credential reference could not be removed. The plugin ignores it.',
      reason_legacy_fallback_remaining: 'An old DSH credential reference is still available from the environment or a .env file. The plugin ignores it because the secure store is authoritative.',
      reason_unknown_token: 'The token kind is invalid.',
      statusDetails: 'Details',
      chooseLanguage: 'en',
    }

    const ru = {
      title: 'Alexish Archive',
      intro: 'Сохраняет сеансы DeepSeek Harness в локальный Alexish Archive и подключает поиск по архиву и инструменты долговременной памяти через MCP.',
      statusTitle: 'Состояние',
      statusDisabled: 'Автоматическая синхронизация выключена',
      statusNotConfigured: 'Не настроено',
      statusIdle: 'Готово',
      statusSyncing: 'Сохранение…',
      statusError: 'Требуется внимание',
      lastSuccess: 'Последняя синхронизация',
      never: 'Никогда',
      pending: 'Ожидают сеансы',
      scanProgress: 'Проверка',
      currentSession: 'Текущий сеанс',
      mcpTitle: 'Поиск по архиву и память (MCP)',
      mcpUnavailable: 'Менеджер MCP недоступен в этом профиле DSH.',
      mcpConnected: 'Подключено',
      mcpWaitingCredentials: 'Ожидает токен чтения',
      mcpConnecting: 'Подключение',
      mcpNotRegistered: 'Не подключено',
      mcpFailed: 'Ошибка подключения',
      mcpTools: 'Доступно инструментов',
      mcpHint: 'Существующий MCP-мост Alexish Archive подключается автоматически. Поиск, чаты, проекты, библиотеки и память остаются ограничены профилем подключения архива.',
      mcpNeedReadToken: 'Укажите токен чтения, чтобы включить поиск по архиву и память.',
      connectionTitle: 'Подключение',
      archiveUrl: 'Адрес архива',
      archiveUrlHint: 'Локальный адрес из Alexish Archive, например http://127.0.0.1:52800',
      executable: 'Исполняемый файл архива',
      executableHint: 'Путь к Alexish.Archive.exe; его запускает MCP-мост.',
      account: 'Название аккаунта',
      accountHint: 'Разделяет сеансы этого профиля Harness внутри архива.',
      includeSubagents: 'Сохранять сеансы субагентов',
      includeSubagentsHint: 'Импортировать также сеансы, которые Harness запускает для делегированной работы.',
      save: 'Сохранить',
      saving: 'Сохранение…',
      saved: 'Сохранено.',
      saveFailed: 'Не удалось сохранить настройки.',
      loading: 'Загрузка настроек…',
      unavailable: 'Настройки плагина Alexish Archive пока недоступны.',
      detect: 'Найти',
      detecting: 'Поиск…',
      detectFound: 'Локальный архив найден.',
      detectNotFound: 'Локальный архив не найден. Укажите адрес и путь вручную.',
      tokenTitle: 'Токены доступа',
      tokenIntro: 'Создай два отдельных подключения Alexish Archive: сборщик для записи сеансов и агента для чтения через MCP.',
      readToken: 'Токен чтения',
      writeToken: 'Токен записи',
      tokenConfigured: 'Настроен',
      tokenNotConfigured: 'Не настроен',
      tokenPlaceholder: 'Вставь новый токен',
      remove: 'Удалить',
      tokenSaved: 'Токены сохранены.',
      tokenCleared: 'Токен удалён.',
      tokenSaveFailed: 'Не удалось сохранить токен.',
      tokenDescription: 'Токен чтения использует MCP-мост. Токен записи нужен только для сохранения сеансов Harness в архив.',
      testTitle: 'Проверка подключения',
      test: 'Проверить подключение',
      testing: 'Проверка…',
      testWrite: 'Подключение записи',
      testRead: 'Подключение чтения',
      testExecutable: 'Исполняемый файл архива',
      testCollection: 'Коллекция DeepSeek Harness',
      ok: 'Успешно',
      failed: 'Ошибка',
      syncTitle: 'Синхронизация сеансов',
      autoSync: 'Автоматическая синхронизация',
      autoSyncHint: 'Автоматически сохранять зафиксированные сообщения, работу инструментов, технические события и вложения.',
      reconcileMinutes: 'Полная сверка истории',
      reconcileMinutesHint: 'Минут между сверками истории. Архив проверяет серверную контрольную сумму и запрашивает только отсутствующие или изменившиеся записи; это восстанавливает историю после отката или восстановления базы по тому же адресу.',
      reconcileInvalid: 'Полная сверка истории должна быть от 1 до 10080 минут.',
      syncNow: 'Импортировать и синхронизировать сейчас',
      syncAccepted: 'Синхронизация запущена.',
      syncNotConfigured: 'Сначала настрой подключение и токены.',
      setupTitle: 'Настройка',
      setup1: 'В Alexish Archive открой «Настройки» → «Данные и подключения» → «Подключения».',
      setup2: 'Создай подключение-сборщик и дай ему право записи в коллекцию DeepSeek Harness. Вставь его токен в поле «Токен записи».',
      setup3: 'Создай подключение-агент и дай ему доступ к коллекциям, проектам и библиотекам, которые может читать модель. Вставь его токен в поле «Токен чтения». Дай чтение коллекции DeepSeek Harness, если модель должна искать собственные сеансы.',
      setup4: 'Запусти архив, сохрани эту страницу и нажми «Проверить подключение». Существующие сеансы импортируются автоматически.',
      setupNote: 'Адрес и исполняемый файл обычно определяются по установленному приложению. Токены шифруются для текущего пользователя Windows средствами DPAPI и не записываются в конфигурацию плагина.',
      tokenSecurity: 'Токены шифруются Windows DPAPI для текущего пользователя Windows. Удалённый токен сохраняет отметку об отзыве, поэтому он не импортируется снова из старых файлов и переменных окружения DSH. Процесс этого же пользователя всё ещё может расшифровать файл, поэтому не давай агенту доступ к каталогу данных архива и этому профилю DSH.',
      tokenStoreError: 'Требуется внимание к защищённому хранилищу токенов',
      reason_missing_url: 'Укажи адрес архива.',
      reason_missing_token: 'Укажи токен записи.',
      reason_invalid_url: 'Нужен локальный адрес http://127.0.0.1:<port>, который показывает Alexish Archive.',
      reason_unauthorized: 'Архив отклонил токен подключения.',
      reason_collection_missing: 'Коллекция DeepSeek Harness недоступна. Перезапусти Alexish Archive и дай право записи в неё.',
      reason_network: 'Alexish Archive недоступен. Запусти его и повтори.',
      reason_attachment_read: 'Не удалось прочитать сохранённое вложение из Harness.',
      reason_state_invalid: 'Локальная позиция синхронизации сброшена; история будет проверена заново.',
      reason_archive_error: 'Alexish Archive не смог выполнить запрос.',
      reason_not_configured: 'Сначала настрой подключение и токены.',
      reason_error: 'Синхронизация не выполнена.',
      reason_missing_executable: 'Исполняемый файл архива отсутствует или неверен.',
      reason_missing_read_token: 'Укажи токен чтения для MCP.',
      reason_missing_write_token: 'Укажи токен записи для синхронизации сеансов.',
      reason_read_failed: 'Архив отклонил подключение чтения.',
      reason_write_failed: 'Архив отклонил подключение записи.',
      reason_token_store_invalid: 'Файл защищённых токенов повреждён.',
      reason_token_store_unreadable: 'Не удалось расшифровать защищённые токены.',
      reason_token_store_unsupported: 'Защищённое хранилище токенов доступно только в Windows.',
      reason_token_store_unavailable: 'Windows PowerShell недоступен для DPAPI.',
      reason_token_store_failed: 'Windows DPAPI не смог защитить токен.',
      reason_token_store_timeout: 'Windows DPAPI не ответил вовремя.',
      reason_legacy_cleanup_failed: 'Не удалось удалить старую копию токена из хранилища DSH. Плагин её игнорирует.',
      reason_legacy_fallback_remaining: 'Старая копия токена всё ещё доступна из переменной окружения или файла .env. Плагин её игнорирует, поскольку защищённое хранилище является основным.',
      reason_unknown_token: 'Неверный тип токена.',
      statusDetails: 'Подробности',
      chooseLanguage: 'ru',
    }

    const boxes = {
      page: {
        display: 'flex', flexDirection: 'column', gap: 12, padding: '4px 2px 24px',
        color: 'var(--dsw-alias-label-primary)', fontSize: 13, lineHeight: 1.45,
      },
      intro: { margin: 0, color: 'var(--dsw-alias-label-secondary)' },
      card: {
        border: '1px solid var(--dsw-alias-border-l1)', borderRadius: 8, padding: 14,
        background: 'var(--dsw-alias-bg-layer-1)', display: 'flex', flexDirection: 'column', gap: 10,
      },
      heading: { margin: 0, fontSize: 14, fontWeight: 600 },
      subheading: { margin: 0, fontSize: 13, fontWeight: 600 },
      subtext: { margin: 0, fontSize: 12, color: 'var(--dsw-alias-label-secondary)' },
      grid: { display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))', gap: 10 },
      field: { display: 'flex', flexDirection: 'column', gap: 4, fontSize: 12, color: 'var(--dsw-alias-label-secondary)' },
      input: {
        font: 'inherit', color: 'var(--dsw-alias-label-primary)', background: 'var(--dsw-alias-bg-base)',
        border: '1px solid var(--dsw-alias-border-l2)', borderRadius: 6, padding: '6px 8px', minWidth: 0,
      },
      row: { display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' },
      checkRow: { display: 'flex', gap: 8, alignItems: 'flex-start', fontSize: 12, color: 'var(--dsw-alias-label-primary)' },
      button: {
        font: 'inherit', fontSize: 12, padding: '6px 10px', borderRadius: 6, cursor: 'pointer',
        background: 'var(--dsw-alias-bg-layer-2)', color: 'var(--dsw-alias-label-primary)',
        border: '1px solid var(--dsw-alias-border-l2)',
      },
      buttonPrimary: {
        font: 'inherit', fontSize: 12, padding: '6px 10px', borderRadius: 6, cursor: 'pointer',
        background: 'var(--dsw-alias-bg-layer-2)', color: 'var(--dsw-alias-brand-primary)',
        border: '1px solid var(--dsw-alias-brand-primary)',
      },
      badge: { fontSize: 11, padding: '2px 7px', borderRadius: 999, border: '1px solid currentColor', whiteSpace: 'nowrap' },
      statusRow: { display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' },
      statusValue: { fontSize: 16, fontWeight: 600 },
      code: { fontFamily: 'Consolas, monospace', fontSize: 11, color: 'var(--dsw-alias-label-secondary)', wordBreak: 'break-word' },
      notice: { padding: '8px 10px', borderRadius: 6, border: '1px solid var(--dsw-alias-border-l1)', background: 'var(--dsw-alias-bg-layer-2)', fontSize: 12 },
      list: { margin: '4px 0 0', paddingLeft: 20, display: 'flex', flexDirection: 'column', gap: 4, fontSize: 12 },
      summary: { cursor: 'pointer', fontSize: 12, fontWeight: 600 },
    }

    function buttonStyle(primary) {
      return primary ? boxes.buttonPrimary : boxes.button
    }

    function stateText(tr, state) {
      switch (state) {
        case 'disabled': return tr('statusDisabled')
        case 'idle': return tr('statusIdle')
        case 'syncing': return tr('statusSyncing')
        case 'error': return tr('statusError')
        default: return tr('statusNotConfigured')
      }
    }

    function mcpText(tr, mcp) {
      if (!mcp?.available) return tr('mcpUnavailable')
      switch (mcp.state) {
        case 'connected': return tr('mcpConnected') + (typeof mcp.toolCount === 'number' ? ` · ${mcp.toolCount}` : '')
        case 'waiting-credentials': return tr('mcpWaitingCredentials')
        case 'connecting':
        case 'reconnecting':
        case 'waiting-authorization': return tr('mcpConnecting')
        case 'failed': return tr('mcpFailed')
        case 'not-registered': return tr('mcpNotRegistered')
        default: return mcp.state || tr('mcpNotRegistered')
      }
    }

    function formatTime(tr, value) {
      if (!value) return tr('never')
      const date = new Date(value)
      return Number.isNaN(date.getTime()) ? String(value) : date.toLocaleString()
    }

    function describeError(tr, error) {
      if (!error) return null
      const reason = KNOWN_REASONS.has(error.code) ? tr(`reason_${error.code}`) : tr('reason_error')
      return { reason, detail: error.detail ? String(error.detail).slice(0, 500) : null }
    }

    return {
      inject: ['slots', 'locale', 'configForms'],
      apply(ctx) {
        const boundT = ctx.locale.bind(NS)
        ctx.effect(() => {
          const enDispose = ctx.locale.register(NS, 'en', en)
          const ruDispose = ctx.locale.register(NS, 'ru', ru)
          return () => { enDispose(); ruDispose() }
        }, 'alexish-archive: dictionaries')
        const form = ctx.configForms.get(ENTRY_ID)

        function Page(props) {
          const tr = props.t ?? boundT
          const [formState, setFormState] = useState(() => form.getSnapshot())
          const [draft, setDraft] = useState({
            archiveUrl: '', archiveExecutable: '', account: 'DeepSeek Harness', includeSubagents: true,
            reconcileMinutes: '360',
          })
          const [initialized, setInitialized] = useState(false)
          const [readToken, setReadToken] = useState('')
          const [writeToken, setWriteToken] = useState('')
          const [status, setStatus] = useState(null)
          const [statusFailure, setStatusFailure] = useState(null)
          const [busy, setBusy] = useState('')
          const [notice, setNotice] = useState(null)
          const [testResult, setTestResult] = useState(null)

          useEffect(() => form.subscribe(() => setFormState(form.getSnapshot())), [form])

          useEffect(() => {
            if (initialized || formState.status !== 'ready' || !formState.value) return
            const value = formState.value
            setDraft({
              archiveUrl: value.archiveUrl ?? '',
              archiveExecutable: value.archiveExecutable ?? '',
              account: value.account ?? 'DeepSeek Harness',
              includeSubagents: value.includeSubagents !== false,
              reconcileMinutes: String(value.reconcileMinutes ?? 360),
            })
            setInitialized(true)
          }, [formState.status, formState.value, initialized])

          const loadStatus = useCallback(async () => {
            try {
              const response = await fetch(STATUS_ROUTE, { cache: 'no-store' })
              const value = await response.json()
              if (value?.ok) {
                setStatus(value)
                setStatusFailure(null)
              } else {
                setStatusFailure(value?.error ?? { code: 'error', detail: null })
              }
            } catch (error) {
              setStatusFailure({ code: 'network', detail: error?.message ?? null })
            }
          }, [])

          useEffect(() => {
            let stopped = false
            const load = async () => {
              if (stopped) return
              await loadStatus()
            }
            void load()
            const timer = setInterval(load, 2000)
            return () => { stopped = true; clearInterval(timer) }
          }, [loadStatus])

          const runAction = async (action, payload = {}) => {
            const response = await fetch(ACTION_ROUTE, {
              method: 'POST', headers: { 'content-type': 'application/json' },
              body: JSON.stringify({ action, ...payload }),
            })
            const value = await response.json().catch(() => ({ ok: false, error: { code: 'error', detail: null } }))
            return value
          }

          const showError = (error) => {
            const text = describeError(tr, error)
            setNotice({ kind: 'error', text: text ? text.reason + (text.detail ? `: ${text.detail}` : '') : tr('saveFailed') })
          }

          const save = async () => {
            if (!initialized) return
            const url = draft.archiveUrl.trim()
            const executable = draft.archiveExecutable.trim()
            const account = draft.account.trim()
            if (url.length > 0 && !/^http:\/\/127\.0\.0\.1:\d+$/.test(url)) {
              setNotice({ kind: 'error', text: tr('reason_invalid_url') })
              return
            }
            if (account.length === 0) {
              setNotice({ kind: 'error', text: tr('saveFailed') })
              return
            }
            const reconcileMinutes = Number(draft.reconcileMinutes)
            if (!Number.isFinite(reconcileMinutes) || reconcileMinutes < 1 || reconcileMinutes > 10080) {
              setNotice({ kind: 'error', text: tr('reconcileInvalid') })
              return
            }
            setBusy('save')
            setNotice(null)
            try {
              const saved = await form.mutate([
                { op: 'set', path: ['archiveUrl'], value: url },
                { op: 'set', path: ['archiveExecutable'], value: executable },
                { op: 'set', path: ['account'], value: account },
                { op: 'set', path: ['includeSubagents'], value: Boolean(draft.includeSubagents) },
                { op: 'set', path: ['reconcileMinutes'], value: Math.floor(reconcileMinutes) },
              ])
              if (!saved) {
                setNotice({ kind: 'error', text: tr('saveFailed') })
                return
              }
              let tokenWarning = null
              const readValue = readToken.trim()
              const writeValue = writeToken.trim()
              if (readValue.length > 0 || writeValue.length > 0) {
                // Both fields are committed by the host in one locked file
                // replacement. A failure keeps the previous pair intact.
                const response = await runAction('set-tokens', {
                  ...(readValue.length > 0 ? { read: readValue } : {}),
                  ...(writeValue.length > 0 ? { write: writeValue } : {}),
                })
                if (!response?.ok) {
                  await loadStatus()
                  const detail = describeError(tr, response?.error)
                  setNotice({
                    kind: 'error',
                    text: detail ? detail.reason + (detail.detail ? `: ${detail.detail}` : '') : tr('tokenSaveFailed'),
                  })
                  return
                }
                if (response.warning) tokenWarning = response.warning
              }
              if (readValue.length > 0) setReadToken('')
              if (writeValue.length > 0) setWriteToken('')
              await loadStatus()
              const warning = tokenWarning ? describeError(tr, tokenWarning) : null
              setNotice({
                kind: 'success',
                text: warning
                  ? `${tr('tokenSaved')} ${warning.reason}`
                  : readValue.length > 0 || writeValue.length > 0 ? tr('tokenSaved') : tr('saved'),
              })
            } catch (error) {
              setNotice({ kind: 'error', text: error?.message ?? tr('saveFailed') })
            } finally {
              setBusy('')
            }
          }

          const detect = async () => {
            setBusy('detect')
            setNotice(null)
            try {
              const value = await runAction('detect')
              if (!value?.ok) {
                showError(value?.error)
                return
              }
              if (value.url) setDraft(previous => ({ ...previous, archiveUrl: value.url }))
              if (value.executable) setDraft(previous => ({ ...previous, archiveExecutable: value.executable }))
              setNotice({
                kind: value.url || value.executable ? 'success' : 'error',
                text: value.url || value.executable ? tr('detectFound') : tr('detectNotFound'),
              })
            } catch (error) {
              setNotice({ kind: 'error', text: error?.message ?? tr('detectNotFound') })
            } finally {
              setBusy('')
            }
          }

          const test = async () => {
            setBusy('test')
            setNotice(null)
            setTestResult(null)
            try {
              const value = await runAction('test')
              setTestResult(value)
              if (value?.ok) setNotice({ kind: 'success', text: tr('ok') })
              else showError(value?.error ?? value?.write?.detail ?? value?.read?.detail)
              await loadStatus()
            } catch (error) {
              setNotice({ kind: 'error', text: error?.message ?? tr('failed') })
            } finally {
              setBusy('')
            }
          }

          const syncNow = async () => {
            setBusy('sync')
            setNotice(null)
            try {
              const value = await runAction('sync')
              if (value?.ok) {
                setNotice({ kind: 'success', text: tr('syncAccepted') })
              } else {
                showError(value?.error)
              }
              await loadStatus()
            } catch (error) {
              setNotice({ kind: 'error', text: error?.message ?? tr('failed') })
            } finally {
              setBusy('')
            }
          }

          const removeToken = async (which) => {
            setBusy(`remove:${which}`)
            setNotice(null)
            try {
              const response = await runAction('unset-token', { which })
              if (response?.ok) {
                const warning = response.warning ? describeError(tr, response.warning) : null
                setNotice({ kind: 'success', text: warning ? `${tr('tokenCleared')} ${warning.reason}` : tr('tokenCleared') })
              }
              else showError(response?.error)
              await loadStatus()
            } catch (error) {
              setNotice({ kind: 'error', text: error?.message ?? tr('tokenSaveFailed') })
            } finally {
              setBusy('')
            }
          }

          const toggleSync = async (enabled) => {
            setBusy('toggle')
            setNotice(null)
            try {
              const saved = await form.set('syncEnabled', enabled)
              if (!saved) setNotice({ kind: 'error', text: tr('saveFailed') })
              await loadStatus()
            } catch (error) {
              setNotice({ kind: 'error', text: error?.message ?? tr('saveFailed') })
            } finally {
              setBusy('')
            }
          }

          const ready = formState.status === 'ready'
          const writable = ready && formState.writable
          const sync = status?.sync
          const mcp = status?.mcp
          const credentials = status?.credentials
          const syncError = describeError(tr, sync?.lastError)
          const tokenStoreError = describeError(tr, status?.tokenStore?.error)
          const disabled = busy.length > 0
          const mcpDetail = mcp?.detail ? String(mcp.detail).slice(0, 500) : null

          return h('div', { style: boxes.page },
            h('p', { style: boxes.intro }, tr('intro')),
            notice ? h('div', { style: boxes.notice, role: 'status' }, notice.text) : null,

            h('section', { style: boxes.card },
              h('h3', { style: boxes.heading }, tr('statusTitle')),
              h('div', { style: boxes.statusRow },
                h('strong', { style: boxes.statusValue }, stateText(tr, sync?.state)),
                sync?.state === 'disabled' ? h('span', { style: { ...boxes.badge, color: 'var(--dsw-alias-state-idle-primary)' } }, tr('statusDisabled')) : null,
                sync?.state === 'error' ? h('span', { style: { ...boxes.badge, color: 'var(--dsw-alias-state-error-primary)' } }, tr('statusError')) : null,
              ),
              sync ? h('div', { style: { ...boxes.grid, fontSize: 12 } },
                h('div', {}, h('div', { style: boxes.subtext }, tr('lastSuccess')), formatTime(tr, sync.lastSuccessAt)),
                h('div', {}, h('div', { style: boxes.subtext }, tr('pending')), String(sync.pendingSessions ?? 0)),
                h('div', {}, h('div', { style: boxes.subtext }, tr('autoSync')), formState.value?.syncEnabled ? tr('statusIdle') : tr('statusDisabled')),
              ) : null,
              sync?.scan ? h('div', { style: boxes.subtext }, `${tr('scanProgress')}: ${sync.scan.done} / ${sync.scan.total}`) : null,
              sync?.scan?.current ? h('div', { style: boxes.code }, `${tr('currentSession')}: ${sync.scan.current}`) : null,
              syncError ? h('div', { style: boxes.statusRow },
                h('span', { style: { ...boxes.badge, color: 'var(--dsw-alias-state-warn-primary)' } }, syncError.reason),
                syncError.detail ? h('span', { style: boxes.code }, syncError.detail) : null,
              ) : null,
              statusFailure ? h('div', { style: boxes.code }, describeError(tr, statusFailure)?.reason ?? tr('reason_error')) : null,
            ),

            h('section', { style: boxes.card },
              h('h3', { style: boxes.heading }, tr('connectionTitle')),
              !ready ? h('p', { style: boxes.subtext }, formState.status === 'loading' ? tr('loading') : tr('unavailable')) : null,
              h('div', { style: boxes.grid },
                h('label', { style: boxes.field }, tr('archiveUrl'),
                  h('input', {
                    style: boxes.input, value: draft.archiveUrl, disabled: !writable || disabled,
                    placeholder: 'http://127.0.0.1:52800', onChange: event => setDraft({ ...draft, archiveUrl: event.target.value }),
                  })),
                h('label', { style: boxes.field }, tr('executable'),
                  h('input', {
                    style: boxes.input, value: draft.archiveExecutable, disabled: !writable || disabled,
                    placeholder: '%LOCALAPPDATA%\\Programs\\Alexish AI\\Archive\\Alexish.Archive.exe', onChange: event => setDraft({ ...draft, archiveExecutable: event.target.value }),
                  })),
                h('label', { style: boxes.field }, tr('account'),
                  h('input', {
                    style: boxes.input, value: draft.account, disabled: !writable || disabled, maxLength: 256,
                    onChange: event => setDraft({ ...draft, account: event.target.value }),
                  })),
              ),
              h('p', { style: boxes.subtext }, tr('archiveUrlHint')),
              h('p', { style: boxes.subtext }, tr('executableHint')),
              h('label', { style: boxes.checkRow },
                h('input', {
                  type: 'checkbox', checked: Boolean(draft.includeSubagents), disabled: !writable || disabled,
                  onChange: event => setDraft({ ...draft, includeSubagents: event.target.checked }),
                }),
                h('span', {}, tr('includeSubagents'), h('div', { style: boxes.subtext }, tr('includeSubagentsHint'))),
              ),
              h('label', { style: boxes.field }, tr('reconcileMinutes'),
                h('input', {
                  style: boxes.input, type: 'number', min: 1, max: 10080,
                  value: draft.reconcileMinutes, disabled: !writable || disabled,
                  onChange: event => setDraft({ ...draft, reconcileMinutes: event.target.value }),
                }),
              ),
              h('p', { style: boxes.subtext }, tr('reconcileMinutesHint')),
              h('div', { style: boxes.row },
                h('button', { style: buttonStyle(false), disabled: disabled, onClick: detect }, busy === 'detect' ? tr('detecting') : tr('detect')),
                h('button', { style: buttonStyle(true), disabled: !writable || disabled, onClick: save }, busy === 'save' ? tr('saving') : tr('save')),
              ),
            ),

            h('section', { style: boxes.card },
              h('h3', { style: boxes.heading }, tr('tokenTitle')),
              h('p', { style: boxes.subtext }, tr('tokenIntro')),
              h('p', { style: boxes.subtext }, tr('tokenDescription')),
              h('p', { style: boxes.subtext }, tr('tokenSecurity')),
              tokenStoreError ? h('div', { style: boxes.notice, role: 'status' },
                `${tr('tokenStoreError')}: ${tokenStoreError.reason}${tokenStoreError.detail ? `: ${tokenStoreError.detail}` : ''}`) : null,
              h('div', { style: boxes.grid },
                h('div', { style: boxes.field },
                  h('div', { style: boxes.row },
                    h('span', {}, tr('readToken')),
                    h('span', { style: { ...boxes.badge, color: credentials?.read?.configured ? 'var(--dsw-alias-state-success-primary)' : 'var(--dsw-alias-state-warn-primary)' } },
                      credentials?.read?.configured ? tr('tokenConfigured') : tr('tokenNotConfigured')),
                  ),
                  h('input', {
                    style: boxes.input, type: 'password', autoComplete: 'off', disabled: disabled || !ready,
                    value: readToken, placeholder: tr('tokenPlaceholder'),
                    onChange: event => setReadToken(event.target.value),
                  }),
                  h('button', {
                    style: boxes.button, disabled: disabled || !credentials?.read?.configured,
                    onClick: () => removeToken('read'),
                  }, tr('remove')),
                ),
                h('div', { style: boxes.field },
                  h('div', { style: boxes.row },
                    h('span', {}, tr('writeToken')),
                    h('span', { style: { ...boxes.badge, color: credentials?.write?.configured ? 'var(--dsw-alias-state-success-primary)' : 'var(--dsw-alias-state-warn-primary)' } },
                      credentials?.write?.configured ? tr('tokenConfigured') : tr('tokenNotConfigured')),
                  ),
                  h('input', {
                    style: boxes.input, type: 'password', autoComplete: 'off', disabled: disabled || !ready,
                    value: writeToken, placeholder: tr('tokenPlaceholder'),
                    onChange: event => setWriteToken(event.target.value),
                  }),
                  h('button', {
                    style: boxes.button, disabled: disabled || !credentials?.write?.configured,
                    onClick: () => removeToken('write'),
                  }, tr('remove')),
                ),
              ),
            ),

            h('section', { style: boxes.card },
              h('h3', { style: boxes.heading }, tr('syncTitle')),
              h('label', { style: boxes.checkRow },
                h('input', {
                  type: 'checkbox', checked: Boolean(formState.value?.syncEnabled), disabled: !writable || disabled,
                  role: 'switch', 'aria-checked': Boolean(formState.value?.syncEnabled),
                  onChange: event => toggleSync(event.target.checked),
                }),
                h('span', {}, tr('autoSync'), h('div', { style: boxes.subtext }, tr('autoSyncHint'))),
              ),
              h('div', { style: boxes.row },
                h('button', { style: buttonStyle(false), disabled: disabled, onClick: test }, busy === 'test' ? tr('testing') : tr('test')),
                h('button', { style: buttonStyle(false), disabled: disabled, onClick: syncNow }, tr('syncNow')),
              ),
              testResult ? h('div', { style: { ...boxes.card, background: 'var(--dsw-alias-bg-base)', padding: 10 } },
                h('div', { style: boxes.statusRow },
                  h('strong', { style: boxes.subheading }, tr('testTitle')),
                  h('span', { style: { ...boxes.badge, color: testResult.ok ? 'var(--dsw-alias-state-success-primary)' : 'var(--dsw-alias-state-warn-primary)' } },
                    testResult.ok ? tr('ok') : tr('failed')),
                ),
                testResult.write ? h('div', {}, `${tr('testWrite')}: ${testResult.write.ok ? tr('ok') : tr('failed')}${testResult.write.ok ? ` · ${tr('testCollection')}: ${testResult.write.collectionFound ? tr('ok') : tr('failed')}` : ''}`) : null,
                testResult.read ? h('div', {}, `${tr('testRead')}: ${testResult.read.configured ? (testResult.read.ok ? tr('ok') : tr('failed')) : tr('tokenNotConfigured')}`) : null,
                testResult.executable ? h('div', {}, `${tr('testExecutable')}: ${testResult.executable.ok ? tr('ok') : tr('failed')}`) : null,
                testResult.write?.detail ? h('div', { style: boxes.code }, describeError(tr, testResult.write.detail)?.reason ?? '') : null,
                testResult.read?.detail ? h('div', { style: boxes.code }, describeError(tr, testResult.read.detail)?.reason ?? '') : null,
              ) : null,
            ),

            h('section', { style: boxes.card },
              h('h3', { style: boxes.heading }, tr('mcpTitle')),
              h('div', { style: boxes.statusRow },
                h('strong', { style: boxes.subheading }, mcpText(tr, mcp)),
                mcp?.available && !credentials?.read?.configured ? h('span', { style: { ...boxes.badge, color: 'var(--dsw-alias-state-warn-primary)' } }, tr('mcpWaitingCredentials')) : null,
              ),
              mcpDetail ? h('div', { style: boxes.code }, mcpDetail) : null,
              h('p', { style: boxes.subtext }, tr('mcpHint')),
              credentials && !credentials.read?.configured ? h('p', { style: boxes.subtext }, tr('mcpNeedReadToken')) : null,
            ),

            h('details', { style: { ...boxes.card, gap: 6 } },
              h('summary', { style: boxes.summary }, tr('setupTitle')),
              h('ol', { style: boxes.list },
                h('li', {}, tr('setup1')),
                h('li', {}, tr('setup2')),
                h('li', {}, tr('setup3')),
                h('li', {}, tr('setup4')),
              ),
              h('p', { style: boxes.subtext }, tr('setupNote')),
            ),
          )
        }

        ctx.slots.inject('settings.section', () => ctx.slots.register({
          name: 'settings.section',
          id: ENTRY_ID,
          order: 90,
          label: () => boundT('title'),
          locale: NS,
        }, Page))
      },
    }
  },
})
