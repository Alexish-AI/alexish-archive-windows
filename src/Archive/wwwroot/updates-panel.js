import { element as el, textButton } from './workspace-components.js';
import { updateDirection, updateLanguage, updateStrings } from './updates-i18n.js';

// About-section panel for update checks. All new labels come from the
// isolated updates-i18n.js module; older shared dictionaries are untouched.
// The panel never starts an installer: it only asks the owner API to compare
// the remembered local folder or to save voluntary schedule settings.
export function createUpdatesPanel({ api, guard }) {
    const node = el('section', { class: 'settings-group update-checks' });
    const state = { directory: null, checkEnabled: false, intervalHours: 24, networkEnabled: false, networkAvailable: false };
    let resultKey = null, resultVersion = null, scheduleKey = null, busy = false;
    let draftEnabled = false, draftInterval = 24, draftNetwork = false, draftDirty = false;

    const language = () => updateLanguage(document.documentElement.lang);
    const strings = () => updateStrings(language());
    const resultText = t => resultKey === 'newerVersion' ? t.newerVersion(resultVersion)
        : resultKey === 'noNewerVersion' ? t.noNewerVersion(resultVersion)
            : resultKey === 'noInstallersFound' ? t.noInstallersFound
                : resultKey === 'checkFailed' ? t.checkFailed : '';
    const scheduleText = t => scheduleKey ? (t[scheduleKey] || '') : '';

    function apply(update) {
        if (!update || typeof update !== 'object') return;
        if ('directory' in update) state.directory = typeof update.directory === 'string' && update.directory ? update.directory : null;
        if (typeof update.checkEnabled === 'boolean') state.checkEnabled = update.checkEnabled;
        if (Number.isInteger(update.intervalHours)) state.intervalHours = update.intervalHours;
        if (typeof update.networkEnabled === 'boolean') state.networkEnabled = update.networkEnabled;
        if (typeof update.networkAvailable === 'boolean') state.networkAvailable = update.networkAvailable;
    }

    function resetDraft() {
        draftEnabled = state.checkEnabled;
        draftInterval = state.intervalHours;
        draftNetwork = state.networkEnabled;
        draftDirty = false;
    }

    async function refresh() {
        try {
            const current = await api('/workspace/updates');
            apply(current);
        } catch { /* keep safe local defaults; the panel still renders */ }
        if (!draftDirty) resetDraft();
        render();
    }

    async function onChoose() {
        if (busy) return;
        const folder = await api('/browse-directory', { purpose: 'installers' });
        if (!folder?.path) return;
        const saved = await api('/workspace/updates/settings', {
            directory: folder.path, checkEnabled: state.checkEnabled,
            intervalHours: state.intervalHours, networkEnabled: state.networkEnabled
        }, { method: 'PUT' });
        apply(saved);
        state.directory = typeof saved?.directory === 'string' && saved.directory ? saved.directory : folder.path;
        resultKey = null; resultVersion = null; scheduleKey = null;
        resetDraft();
        render();
    }

    async function onCheck() {
        if (busy) return;
        let directory = state.directory;
        if (!directory) {
            const folder = await api('/browse-directory', { purpose: 'installers' });
            if (!folder?.path) return;
            directory = folder.path;
        }
        busy = true; resultKey = null; resultVersion = null; scheduleKey = null;
        render();
        try {
            const result = await api('/workspace/updates/check', { directory }, { method: 'POST' });
            apply(result);
            state.directory = typeof result?.directory === 'string' && result.directory ? result.directory : directory;
            if (result?.status === 'newer' && result.version) {
                resultKey = 'newerVersion'; resultVersion = result.version;
            } else if (result?.status === 'current' && result.version) {
                resultKey = 'noNewerVersion'; resultVersion = result.version;
            } else {
                resultKey = 'noInstallersFound'; resultVersion = null;
            }
        } catch {
            resultKey = 'checkFailed'; resultVersion = null;
        } finally {
            busy = false;
            if (!draftDirty) resetDraft();
            render();
        }
    }

    async function onSaveSchedule() {
        if (busy) return;
        const enabled = draftEnabled;
        const interval = draftInterval;
        const network = state.networkAvailable ? draftNetwork : false;
        if (!Number.isInteger(interval) || interval < 1 || interval > 720) {
            scheduleKey = 'scheduleInvalidInterval'; render(); return;
        }
        if (enabled && !state.directory) {
            scheduleKey = 'scheduleNeedsFolder'; render(); return;
        }
        busy = true; scheduleKey = null; render();
        try {
            const saved = await api('/workspace/updates/settings', {
                directory: state.directory, checkEnabled: enabled, intervalHours: interval, networkEnabled: network
            }, { method: 'PUT' });
            apply(saved);
            resetDraft();
            scheduleKey = 'scheduleSaved';
        } catch {
            scheduleKey = 'scheduleError';
        } finally {
            busy = false; render();
        }
    }

    function render() {
        const lang = language();
        const t = strings();
        const rtl = updateDirection(lang) === 'rtl';
        node.setAttribute('lang', lang);
        node.setAttribute('dir', rtl ? 'rtl' : 'ltr');
        document.documentElement.setAttribute('dir', rtl ? 'rtl' : 'ltr');

        const checkLabel = busy ? t.checking : (state.directory ? t.checkNow : t.checkNoFolder);
        const checkButton = textButton(checkLabel, guard(onCheck), 'update-check-now');
        checkButton.disabled = busy;
        const chooseButton = textButton(t.chooseFolder, guard(onChoose), 'update-choose-folder');
        chooseButton.disabled = busy;
        const result = el('p', { role: 'status', 'aria-live': 'polite', class: 'update-check-result' }, resultText(t));

        const enabledInput = el('input', { type: 'checkbox', name: 'updateCheckEnabled' });
        enabledInput.checked = draftEnabled;
        enabledInput.disabled = busy || !state.directory;
        enabledInput.addEventListener('change', () => { draftEnabled = enabledInput.checked; draftDirty = true; });
        const intervalInput = el('input', { type: 'number', name: 'updateCheckIntervalHours', min: '1', max: '720', step: '1', required: true });
        intervalInput.value = String(draftInterval);
        intervalInput.disabled = busy;
        intervalInput.addEventListener('input', () => { draftInterval = intervalInput.valueAsNumber; draftDirty = true; });
        const saveButton = textButton(t.saveSchedule, guard(onSaveSchedule), 'update-save-schedule');
        saveButton.disabled = busy;

        const networkInput = el('input', { type: 'checkbox', name: 'updateNetworkEnabled' });
        networkInput.checked = state.networkAvailable ? draftNetwork : false;
        networkInput.disabled = busy || !state.networkAvailable;
        networkInput.addEventListener('change', () => { draftNetwork = networkInput.checked; draftDirty = true; });

        const scheduleStatus = el('p', { role: 'status', 'aria-live': 'polite', class: 'update-schedule-status' }, scheduleText(t));
        const folderLine = el('p', { class: 'update-folder-line' }, el('strong', {}, t.folderLabel + ': '),
            state.directory || t.folderNotChosen);

        node.replaceChildren(
            el('h3', {}, t.updatesTitle),
            folderLine,
            el('div', { class: 'settings-actions update-check-actions' }, checkButton, chooseButton),
            result,
            el('p', { class: 'muted update-local-hint' }, t.localCheckHint),
            el('p', { class: 'muted update-local-limits' }, t.localLimits),
            el('div', { class: 'settings-group update-schedule' },
                el('h3', {}, t.scheduleTitle),
                el('label', { class: 'choice-line' }, enabledInput, ' ', t.scheduleEnable),
                el('label', {}, t.intervalLabel + ' ', intervalInput),
                el('p', { class: 'muted update-schedule-hint' }, t.scheduleHint),
                el('div', { class: 'settings-actions' }, saveButton),
                scheduleStatus),
            el('div', { class: 'settings-group update-network' },
                el('h3', {}, t.networkTitle),
                el('label', { class: 'choice-line' }, networkInput, ' ', t.networkEnable),
                el('p', { class: 'muted update-network-hint' }, state.networkAvailable ? t.networkHint : t.networkUnavailable)));
    }

    node.refresh = refresh;
    node.state = state;
    render();
    return node;
}
