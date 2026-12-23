import { byteText, dateText, element as el, iconButton, textButton } from './workspace-components.js';
import { label, option } from './workspace-search.js';
import { createJobControls, createModelSettings } from './workspace-llm.js';
import { detailedByteText } from './workspace-format.js';
import { sections, strings as t } from './workspace-strings.js';
import { agentLanButton } from './agent-lan.js';
import { organizeArchive } from './organization-wizard.js';
import { chatCategoryNames, chatCategoryPreference } from './chat-categories.js';
import { importPanel, tr } from './workspace-imports.js';
import { createConflictEntry } from './import-conflicts.js';
import { showOperation } from './operation-progress.js';
import { createJournal } from './workspace-journal.js';
import { operationText, operationStage } from './operations-i18n.js';
import { LANGUAGES, resolveLanguage } from './locales/languages.js';
import { createUpdatesPanel } from './updates-panel.js';

const must = id => document.getElementById(id);

function openDialog(dialog) {
    if (!dialog.open) dialog.showModal();
}

function wireClose() {
    for (const button of document.querySelectorAll('dialog [data-close]')) {
        button.setAttribute('aria-label', t.close);
        button.addEventListener('click', () => button.closest('dialog').close());
    }
}

// Existing administration routes remain attached to the owner's session, accessible from Settings.
export function createSettings({ api, guard, persist, preferences, general, theme, status, changed, findings, openItem, openTasks: openOperationCenter }) {
    const categories = el('nav', { class: 'settings-categories', 'aria-label': sections.settings });
    const body = el('div', { class: 'settings-content' });
    const banner = el('div', { class: 'settings-banner' }, el('h1', {}, sections.settings));
    const layout = el('div', { class: 'settings-layout' }, categories, body);
    const nodes = el('section', { class: 'workspace-view settings-view', 'aria-label': sections.settings }, banner, layout);
    const legacy = must('settings-form');
    const browser = legacy.elements.viewerBrowser;
    browser.setAttribute('aria-label', t.browserName);
    const start = el('select', {}, ...Object.entries(sections)
        .filter(([id]) => !['settings', 'help'].includes(id))
        .map(([id, name]) => option(id, name)));
    start.value = general.start || 'search';
    const themePicker = el('select', {}, option('system', t.system), option('light', t.light), option('dark', t.dark));
    themePicker.value = general.theme || 'system';
    const selectValues = values => el('select', {}, ...values.map(value => option(value, value)));
    const font = selectValues(['Segoe UI', 'Arial', 'Verdana']);
    const code = selectValues(['Consolas', 'Cascadia Mono', 'Courier New']);
    const density = el('select', {}, option('dense', t.dense), option('normal', t.balanced), option('spacious', t.spacious));
    const size = value => el('input', { type: 'number', min: '11', max: '22', value: value || 14, required: true });
    const fontSize = size(general.fontSize), chatSize = size(general.chatFontSize), docSize = size(general.documentFontSize);
    font.value = general.font || 'Segoe UI';
    code.value = general.codeFont || 'Consolas';
    density.value = general.density || 'normal';
    const appearance = el('section', { class: 'settings-section', hidden: true },
        el('h2', {}, t.appearance), label(t.theme, themePicker), label(t.uiFont, font),
        label(t.uiFontSize, fontSize), label(t.uiDensity, density), label(t.chatFont, chatSize),
        label(t.documentFont, docSize), label(t.codeFont, code));
    const backupInterval = el('input', { name: 'backupIntervalHours', type: 'number', min: '0', max: '720', required: true });
    const backupRetention = el('input', { name: 'backupRetentionDays', type: 'number', min: '0', max: '3650', required: true });
    const autoOpen = el('input', { name: 'openOnStartup', type: 'checkbox' });
    const notifyProblems = el('input', { name: 'notifyProblems', type: 'checkbox' });
    const notifyBackups = el('input', { name: 'notifyBackups', type: 'checkbox' });
    const storage = el('section', { class: 'settings-section', hidden: true });
    const tasks = el('section', { class: 'settings-section', hidden: true });
    const importSection = el('form', { class: 'settings-section settings-form', id: 'settings-import-form', hidden: true });
    const backupSection = el('form', { class: 'settings-section settings-form', id: 'settings-backup-form', hidden: true });
    const connectionsSection = el('form', { class: 'settings-section settings-form', id: 'settings-connections-form', hidden: true });
    const models = createModelSettings({ api, guard, changed });
    const modelJobs = createJobControls(api, guard, findings);
    const controls = el('div', { class: 'settings-actions' });
    const categoryNames = editChatCategoryNames({ guard, persist, changed });
    const about = el('section', { class: 'settings-section' });
    const journal = createJournal({ api, guard, openImport: view => importPanel(api, dashboardDialog, view), openItem, openRoute,
        preferences: preferences || {}, persist });
    body.append(legacy, appearance, storage, importSection, backupSection, models.node, connectionsSection, categoryNames, tasks, about);
    layout.append(journal.node);
    journal.applyLayout();
    let selectionEntries = [];
    let selections = new Map();
    async function chooseCategory(key) {
        const entry = selections.get(key) || selections.get('general');
        if (!entry) return;
        const formSections = [legacy, importSection, backupSection, connectionsSection];
        const externalSections = [appearance, storage, models.node, categoryNames, tasks, about];
        const inForm = formSections.includes(entry.section);
        for (const section of formSections) section.hidden = !inForm || section !== entry.section;
        for (const section of externalSections) section.hidden = inForm || section !== entry.section;
        const current = [...selections.keys()].find(candidate => selections.get(candidate) === entry);
        [...categories.children].forEach((button, index) => button.setAttribute('aria-current', String(selectionEntries[index][0] === current)));
        if (entry.section === storage) await refreshStorage();
        if (entry.section === importSection) void conflictsEntry.refresh();
        modelJobs.setActive(entry.section === tasks);
        if (entry.section === tasks) await refreshTasks();
        if (entry.section === models.node) await models.refresh();
        if (entry.section === about) await refreshAbout();
    }
    function openRoute(route) {
        if (!route) return;
        if (route === 'journal') { journal.open(); return; }
        if (route === 'imports') { chooseCategory('imports'); return; }
        if (route === 'conflicts') { importPanel(api, dashboardDialog, 'conflicts'); return; }
        if (route === 'maintenance') { chooseCategory('tasks'); return; }
        chooseCategory(route);
    }
    let diagnosticsButton;
    const updatesPanel = createUpdatesPanel({ api, guard });
    async function refreshAbout() {
        const info = await api('/workspace/about');
        about.replaceChildren(el('h2', {}, t.aboutArchive), el('p', {}, t.version + ' ' + info.version), updatesPanel,
            el('div', { class: 'settings-actions' }, diagnosticsButton || ''));
        await updatesPanel.refresh();
    }
    const originalCodex=legacy.elements.codexRoot;
    const originalBackup=legacy.elements.backupDirectory;
    originalBackup.setAttribute('aria-label', t.backupDirectoryLabel);
    const originalExtension=legacy.elements.extensionOrigin;
    const originalAutostart=legacy.elements.autostart;
    const backupNow=legacy.querySelector('#backup-now');
    const restoreOpen=legacy.querySelector('#restore-open');
    const originalIntro=legacy.querySelector('p')?.textContent || '';
    legacy.classList.add('settings-section','settings-form');
    legacy.querySelector('.dialog-heading')?.remove();
    // Autonyms are intentionally not translated: every user recognizes their
    // own language in the list regardless of the current interface language.
    const language = el('select', { 'aria-label': t.language }, ...LANGUAGES.map(item => option(item.code, item.name)));
    language.value = resolveLanguage(document.documentElement.lang).language;
    language.addEventListener('change', guard(async () => {
        await api('/language', { language: language.value }, { method: 'PUT' });
        const url = new URL(location.href);
        url.searchParams.set('section', 'settings');
        location.replace(url.href);
    }));
    const setup = textButton(t.runSetupWizard, guard(async () => {
        setup.disabled = true;
        try {
            const result = await api('/setup', {});
            if (result.changed) location.replace(location.pathname + '?section=search');
        } finally { setup.disabled = false; }
    }));
    const browseButton = (field, purpose) => textButton(t.chooseStorageFolder, guard(async () => {
        const selected = await api('/browse-directory', { purpose, initial: field.value || '' });
        if (selected.path) field.value = selected.path;
    }));
    const saveButton = () => el('button', { type: 'submit', class: 'primary' }, t.save);
    const backupEnabled = el('input', { name: 'backupEnabled', type: 'checkbox' });
    const backupProgress = el('p', { role: 'status' });
    originalCodex.removeAttribute('placeholder');
    originalBackup.removeAttribute('placeholder');
    originalExtension.removeAttribute('placeholder');
    legacy.replaceChildren(
        el('h2', {}, t.settingsGeneral),
        el('p', { class: 'muted' }, t.localDataNotice || originalIntro),
        el('div', { class: 'settings-group' }, el('h3', {}, t.launchGroup),
            label(t.language, language), label(t.startup, start),
            el('label', { class: 'choice-line' }, originalAutostart, t.autostartSummary),
            el('label', { class: 'choice-line' }, autoOpen, t.openOnStartup)),
        el('div', { class: 'settings-group' }, el('h3', {}, t.notificationsGroup),
            el('label', { class: 'choice-line' }, notifyProblems, t.notifyProblems)),
        el('div', { class: 'settings-group' }, label(t.browserName, browser),
            el('p', { class: 'muted' }, t.browserHint)),
        el('div', { class: 'settings-actions' }, setup, saveButton()));
    const importActions = el('div', { class: 'settings-actions' });
    importSection.append(el('h2', {}, t.importSettings),
        el('p', { class: 'muted' }, t.codexFolderHint),
        label(t.codexFolderLabel, originalCodex), browseButton(originalCodex, 'codex'),
        el('div', { class: 'settings-actions' }, saveButton()), importActions);
    backupSection.append(el('h2', {}, t.backupSettings),
        el('p', { class: 'muted' }, t.backupVoluntary),
        el('label', { class: 'choice-line' }, backupEnabled, t.backupEnable),
        el('div', { class: 'settings-group' }, el('h3', {}, t.backupDirectoryLabel),
            originalBackup, el('p', { class: 'muted' }, t.backupDirectoryHint), browseButton(originalBackup, 'backup')),
        el('div', { class: 'settings-group' }, el('h3', {}, t.backupScheduleGroup),
            label(t.backupIntervalHours, backupInterval), label(t.backupRetentionDays, backupRetention),
            el('p', { class: 'muted' }, t.backupRetentionHint)),
        el('div', { class: 'settings-group' }, el('h3', {}, t.notificationsGroup),
            el('label', { class: 'choice-line' }, notifyBackups, t.notifyBackups)),
        el('div', { class: 'settings-actions' }, backupNow, restoreOpen, saveButton()), backupProgress);
    const connectionsActions = el('div', { class: 'settings-actions' });
    connectionsSection.append(el('h2', {}, t.connectionsSettings),
        label(t.extensionOriginLabel, originalExtension),
        el('div', { class: 'settings-actions' }, saveButton()), connectionsActions);
    selectionEntries = [
        ['general', t.settingsGeneral, legacy], ['appearance', t.appearance, appearance], ['storage', t.storage, storage],
        ['imports', t.importSettings, importSection], ['backup', t.backupSettings, backupSection],
        ['models', t.modelsTitle, models.node], ['connections', t.connectionsSettings, connectionsSection],
        ['categories', t.chatCategorySettings, categoryNames], ['tasks', t.tasksTitle, tasks], ['about', t.aboutArchive, about]
    ];
    selections = new Map(selectionEntries.map(([key, name, section]) => [key, { name, section }]));
    for (const [key, name] of selectionEntries)
        categories.append(textButton(name, guard(async () => { await chooseCategory(key); })));
    start.setAttribute('aria-label', t.startup);
    themePicker.setAttribute('aria-label', t.theme);
    appearance.addEventListener('change', guard(async () => {
        if (![fontSize, chatSize, docSize].every(input => input.reportValidity())) return;
        const next = { ...general, theme: themePicker.value, font: font.value, fontSize: fontSize.valueAsNumber, density: density.value,
            chatFontSize: chatSize.valueAsNumber, documentFontSize: docSize.valueAsNumber, codeFont: code.value };
        await persist('general', next);
        Object.assign(general, next);
        theme();
    }));

    let loaded = false;
    async function load() {
        if (loaded) return;
        const [current, viewer] = await Promise.all([api('/status'), api('/viewer-browsers')]);
        const matched = viewer.browsers.some(item => item.id === viewer.selectedId);
        browser.replaceChildren(option('', viewer.selectedId && !matched ? t.browserMissing : t.browserChoose),
            ...viewer.browsers.map(item => option(item.id, item.name)));
        browser.value = matched ? viewer.selectedId : '';
        browser.disabled = !viewer.browsers.length;
        originalCodex.value = current.codexRoot || '';
        originalBackup.value = current.backupDirectory || '';
        originalAutostart.checked = current.autostart;
        autoOpen.checked = current.openOnStartup;
        notifyProblems.checked = current.notifyProblems;
        notifyBackups.checked = current.notifyBackups;
        backupEnabled.checked = current.backupEnabled;
        backupInterval.value = current.backupIntervalHours;
        backupRetention.value = current.backupRetentionDays;
        loaded = true;
    }

    // Each section is its own form and posts only its own values. Native
    // validation therefore applies only to the visible section; unsaved drafts
    // in other forms remain in the DOM when the user switches categories.
    legacy.addEventListener('submit', guard(async event => {
        event.preventDefault();
        const values = {
            autostart: originalAutostart.checked,
            openOnStartup: autoOpen.checked, notifyProblems: notifyProblems.checked
        };
        if (browser.value) values.viewerBrowser = browser.value;
        await api('/settings', { section: 'general', ...values });
        const next = { ...general, start: start.value };
        await persist('general', next);
        Object.assign(general, next);
        changed(t.saved);
        await status();
    }));
    importSection.addEventListener('submit', guard(async event => {
        event.preventDefault();
        await api('/settings', { section: 'imports', codexRoot: originalCodex.value.trim() });
        changed(t.saved);
        await status();
    }));
    backupSection.addEventListener('submit', guard(async event => {
        event.preventDefault();
        await api('/settings', { section: 'backup',
            backupEnabled: backupEnabled.checked, backupDirectory: originalBackup.value.trim(),
            backupIntervalHours: backupInterval.valueAsNumber, backupRetentionDays: backupRetention.valueAsNumber,
            notifyBackups: notifyBackups.checked });
        changed(t.saved);
        await status();
    }));
    connectionsSection.addEventListener('submit', guard(async event => {
        event.preventDefault();
        const origin = originalExtension.value.trim();
        await api('/settings', origin ? { section: 'connections', extensionOrigin: origin } : { section: 'connections' });
        originalExtension.value = '';
        changed(t.saved);
        await status();
    }));
    wireClose();
    backupNow.addEventListener('click', guard(async () => {
        backupNow.disabled = true;
        backupProgress.textContent = '';
        try {
            const result = await showOperation(api, '/backup', {}, backupProgress);
            changed(result.sftpUploaded === false ? t.backupLocalOnly : result.sftpUploaded ? t.backupLocalAndSftp : t.backupSaved);
        } finally { backupNow.disabled = false; backupProgress.textContent = ''; }
    }));
    restoreOpen.before(textButton(t.sftpSettings, guard(() => editSftp(api, guard, changed))));
    restoreOpen.addEventListener('click', guard(async () => {
        const backups = await api('/backups');
        const { connection } = await api('/backups/sftp/settings');
        const form = must('restore-form');
        const copies = form.elements.backup;
        const remote = must('restore-sftp');
        const local = backups.map(item => option(item.path, item.size == null ? item.name : item.name + ' · ' + detailedByteText(item.size)));
        remote.hidden = !connection;
        remote.onclick = guard(async () => {
            const items = await api('/backups/sftp');
            const list = items.map(item => {
                const row = option(item.name, item.name + ' · ' + detailedByteText(item.size));
                row.dataset.sftp = 'true';
                return row;
            });
            copies.replaceChildren(...local, ...list);
            if (list.length) list[0].selected = true;
            else changed(t.noSftpCopies);
            form.querySelector('button[type=submit]').disabled = !copies.options.length;
        });
        if (!backups.length && !connection) throw Error(t.noBackups);
        copies.replaceChildren(...local);
        form.querySelector('button[type=submit]').disabled = !copies.options.length;
        form.elements.target.value = '';
        openDialog(must('restore-dialog'));
    }));
    must('restore-folder').addEventListener('click', guard(async () => {
        const result = await api('/browse-directory', { purpose: 'restore' });
        if (result.path) must('restore-form').elements.target.value = result.path;
    }));
    must('restore-form').addEventListener('submit', guard(async event => {
        event.preventDefault();
        const form = event.currentTarget;
        const submit = form.querySelector('button[type=submit]');
        const progress = form.querySelector('[role=status]');
        submit.disabled = true;
        progress.textContent = '';
        try {
            const copies = form.elements.backup;
            const source = copies.selectedOptions[0]?.dataset.sftp === 'true' ? { sftpBackup: copies.value } : { backupDirectory: copies.value };
            const result = await showOperation(api, '/restore', { ...source, targetDirectory: form.elements.target.value }, progress);
            changed(result.message || t.backupRestored);
            if (result.url) {
                const url = new URL(result.url);
                if (url.protocol === 'http:' && url.hostname === '127.0.0.1') window.open(url.href, '_blank', 'noopener');
            }
            must('restore-dialog').close();
        } finally { submit.disabled = !form.elements.backup.options.length; progress.textContent = ''; }
    }));
    must('restore-form').append(el('p', { role: 'status' }));
    const { sources, imports, submitImport } = createImports(api, guard);
    const showConnections = createConnections(api, guard, changed);
    must('import-form').addEventListener('submit', guard(submitImport));
    const wizardButton = textButton(t.wizardTitle, guard(() => organizeArchive({ api, guard, findings, openItem })));
    diagnosticsButton = textButton(t.diagnostics, guard(async () => { await status(); openDialog(must('status-dialog')); }));
    const importDataButton = textButton(t.importData, () => openDialog(must('import-dialog')));
    const importSettingsButton = textButton(tr('settings'), guard(() => importPanel(api, dashboardDialog, 'settings')));
    const importsButton = textButton(t.imports, guard(imports));
    const conflictsEntry = createConflictEntry(api, guard(() => importPanel(api, dashboardDialog, 'conflicts')));
    const sourcesButton = textButton(t.sources, guard(sources));
    const connectionsButton = textButton(t.connections, guard(showConnections));
    const lanButton = agentLanButton(api);
    const indexButton = textButton(operationText().kinds.indexing, guard(async () => {
        const result = await showOperation(api, '/workspace/search/reindex', {});
        changed(operationText().kinds.indexing + ' · ' + result.indexed);
    }));
    importActions.append(importDataButton, importSettingsButton, importsButton, conflictsEntry.node, sourcesButton);
    connectionsActions.append(connectionsButton, lanButton);
    const storageData = el('dl', { class: 'file-properties' });
    const verification = el('p', { role: 'status' });
    let checking;
    const verify = textButton(t.originalsCheck, guard(async () => {
        if (checking) return checking.abort();
        const controller = new AbortController();
        checking = controller;
        verify.textContent = t.originalsCancel;
        verification.textContent = '';
        try {
            const result = await showOperation(api, '/workspace/storage/verify', {}, verification, controller.signal);
            verification.textContent = t.originalsReport(result);
        } catch (reason) { verification.textContent = reason.name === 'AbortError' ? t.originalsCancelled : reason.message; }
        finally { checking = null; verify.textContent = t.originalsCheck; }
    }));
    const storageLocationField = el('input', { type: 'text', readonly: true, 'aria-label': t.currentStorage });
    const locationStatus = el('p', { role: 'status' });
    let lastLocation = null;
    const openStorage = textButton(t.openStorageFolder, guard(async () => { await api('/workspace/storage/open', {}); }));
    const changeStorage = textButton(t.changeStorageLocation, guard(() => openMoveDialog()));
    storage.append(el('h2', {}, t.storage), el('h3', {}, t.storageLocation),
        label(t.currentStorage, storageLocationField), el('div', { class: 'preview-actions' }, openStorage, changeStorage),
        el('p', { class: 'muted' }, t.storageMoveHint), locationStatus,
        el('div', { class: 'settings-group' }, el('h3', {}, t.storageInfoGroup), storageData, verify, verification),
        el('div', { class: 'settings-actions' }, wizardButton, indexButton));
    function openMoveDialog() {
        const content = dashboardDialog(t.changeStorageLocation);
        const dialog = content.closest('dialog');
        const form = el('form');
        const destinationInput = el('input', { name: 'destination', required: true });
        const feedback = el('p', { role: 'status' });
        const progress = el('p', { role: 'status' });
        let checked = '';
        const choose = textButton(t.chooseStorageFolder, guard(async () => {
            const selected = await api('/browse-directory', { purpose: 'storage', initial: destinationInput.value || '' });
            if (selected.path) {
                destinationInput.value = selected.path;
                checked = '';
                confirm.disabled = true;
                feedback.textContent = '';
            }
        }));
        const validate = textButton(t.storageValidate, guard(async () => {
            feedback.textContent = '';
            const result = await api('/workspace/storage/validate', { destination: destinationInput.value });
            if (!result.ok) { checked = ''; confirm.disabled = true; feedback.textContent = result.error; return; }
            checked = destinationInput.value;
            confirm.disabled = false;
            feedback.textContent = t.storageValidationOk(detailedByteText(result.requiredBytes), detailedByteText(result.availableBytes));
        }));
        const confirm = el('button', { type: 'submit', class: 'primary', disabled: true }, t.storageMoveConfirm);
        const cancel = textButton(t.cancel, () => dialog.close());
        const rollbackButton = textButton(t.rollbackStorage, guard(async () => {
            if (!lastLocation?.previous || !window.confirm(t.confirmStorageRollback)) return;
            await startMove(true);
        }));
        rollbackButton.hidden = !lastLocation?.previous;
        rollbackButton.title = lastLocation?.previous || '';
        destinationInput.addEventListener('input', () => { if (destinationInput.value !== checked) { checked = ''; confirm.disabled = true; feedback.textContent = ''; } });
        let timer;
        dialog.addEventListener('close', () => clearInterval(timer), { once: true });
        async function startMove(back) {
            confirm.disabled = validate.disabled = choose.disabled = rollbackButton.disabled = true;
            destinationInput.readOnly = true;
            feedback.textContent = '';
            progress.textContent = t.storageMoveStarted;
            try {
                const result = await api('/workspace/storage/location', { confirmed: true, rollback: back, destination: destinationInput.value });
                progress.textContent = t.storageMoveStarted + ' ' + (result.automaticRestart ? t.storageMoveAndReopen : t.storageMoveAndRestart);
                timer = setInterval(guard(async () => {
                    try {
                        const state = await api('/workspace/storage/progress/' + result.id);
                        progress.textContent = t.storageProgress(state.percent == null ? null : Math.round(state.percent), operationStage(state));
                    } catch { clearInterval(timer); }
                }), 700);
            } catch (error) {
                feedback.textContent = error.message;
                progress.textContent = '';
                confirm.disabled = validate.disabled = choose.disabled = false;
                rollbackButton.disabled = !lastLocation?.previous;
                destinationInput.readOnly = false;
            }
        }
        form.addEventListener('submit', guard(async event => {
            event.preventDefault();
            if (confirm.disabled || !checked || checked !== destinationInput.value) return;
            await startMove(false);
        }));
        form.append(el('p', { class: 'muted' }, t.storageMoveHint), el('p', { class: 'muted' }, t.storageChooseHint),
            label(t.newStorageFolder, destinationInput), el('div', { class: 'preview-actions' }, choose, validate),
            feedback, progress, el('div', { class: 'actions' }, confirm, cancel, rollbackButton));
        content.append(form);
    }
    async function refreshStorage() {
        const [{ root, free, stats }, location] = await Promise.all([api('/workspace/storage'), api('/workspace/storage/location')]);
        lastLocation = location;
        storageLocationField.value = root;
        storageData.replaceChildren(...[
            [t.pgDatabase, detailedByteText(stats.database)], [t.attachments, detailedByteText(stats.attachments)],
            [t.imports, detailedByteText(stats.exports)], [t.freeSpace, detailedByteText(free)],
            [t.referencedHashes, stats.shared], [t.missingOriginalLinks, stats.missingReferences]
        ].flatMap(([name, value]) => [el('dt', {}, name), el('dd', {}, String(value))]));
        const transfer = location.status;
        locationStatus.textContent = {
            completed: t.storageMoveCompleted, interrupted: t.storageMoveInterrupted, failed: transfer?.error
        }[transfer?.state] || '';
    }

    const taskData = el('div', { class: 'admin-list' });
    let isPaused = false;
    const pause = textButton(t.pauseCollection, guard(async () => {
        await api('/collection-pause', { paused: !isPaused }, { method: 'PUT' });
        await refreshTasks();
    }));
    tasks.append(el('h2', {}, t.tasksTitle),
        el('div', { class: 'preview-actions' }, pause, textButton(t.refresh, guard(refreshTasks)),
            textButton(t.llmProjects, guard(() => modelJobs.queue('projects'))),
            textButton(t.llmMemory, guard(() => modelJobs.queue('memory'))),
            textButton(t.llmSchedule, guard(modelJobs.schedule))), taskData, modelJobs.list);
    async function refreshTasks() {
        const [current, jobs] = await Promise.all([api('/status'), api('/imports')]);
        isPaused = current.collectionPaused;
        pause.textContent = isPaused ? t.resumeCollection : t.pauseCollection;
        const pending = jobs.filter(job => ['queued', 'running', 'handling', 'failed'].includes(job.state));
        taskData.replaceChildren(...(pending.length ? pending.map(job => el('p', { class: 'admin-entry' },
            job.name + ' · ' + ({ queued: t.queuedImport, running: t.runningImport, handling: tr('handling'), failed: t.error })[job.state])) :
            [el('p', { class: 'muted' }, t.noPendingImports)]));
        await modelJobs.refresh();
    }
    void chooseCategory('general');
    return { node: nodes, load, openTasks() { openOperationCenter?.(); }, openCategory(key) { return chooseCategory(key); }, openJournal() { journal.open(); }, openRoute };
}

function editChatCategoryNames({ guard, persist, changed }) {
    const fields = Object.entries(chatCategoryNames.defaults).map(([key, name]) => ({
        key, name, input: el('input', { type: 'text', maxlength: 80, placeholder: name, value: chatCategoryNames.overrides[key] || '' })
    }));
    const fieldset = el('fieldset', { class: 'category-name-fields' }, ...fields.map(({ name, input }) => label(name, input)));
    const submit = el('button', { type: 'submit', class: 'primary' }, t.save);
    const form = el('form', { class: 'settings-section', 'aria-label': t.chatCategorySettings, hidden: true }, el('h2', {}, t.chatCategorySettings),
        el('p', { class: 'muted' }, t.chatCategoryDefaultHint), fieldset, submit);
    form.addEventListener('submit', guard(async event => {
        event.preventDefault();
        if (submit.disabled) return;
        fieldset.disabled = submit.disabled = true;
        try {
            const names = Object.fromEntries(fields.map(({ key, input }) => [key, input.value.trim()]).filter(([, name]) => name));
            await persist(chatCategoryPreference, names);
            chatCategoryNames.replace(names);
            for (const { key, input } of fields) input.value = names[key] || '';
            changed(t.chatCategoryNamesSaved);
        } finally { fieldset.disabled = submit.disabled = false; }
    }));
    return form;
}

async function editSftp(api, guard, changed) {
    const { connection, keyConfigured } = await api('/backups/sftp/settings');
    const content = dashboardDialog(t.sftpSettings);
    const dialog = content.closest('dialog');
    const form = el('form', { class: 'settings-section' });
    if (!keyConfigured) {
        const key = el('input', { type: 'password', autocomplete: 'new-password' });
        const field = label(t.sftpRecoveryKey, key);
        const generated = textButton(t.sftpGenerateKey, guard(async () => {
            const result = await api('/backups/sftp/key', { key: key.value.trim() });
            const output = el('input', { type: 'text', readonly: true, 'aria-label': t.sftpRecoveryKey, value: result.key });
            const proceed = textButton(t.sftpKeySaved, guard(async () => { dialog.close(); await editSftp(api, guard, changed); }));
            content.replaceChildren(el('p', {}, t.sftpKeyReminder), output, proceed);
            output.select();
        }));
        content.append(el('p', {}, t.sftpKeyIntro), field, generated);
        return;
    }
    const names = [
        ['host', t.sftpHost, { required: true, maxlength: 253 }],
        ['port', t.sftpPort, { required: true, type: 'number', min: 1, max: 65535, value: 22 }],
        ['user', t.sftpUser, { required: true, maxlength: 256, autocomplete: 'off' }],
        ['directory', t.sftpDirectory, { required: true, maxlength: 1024, placeholder: '/archive-backups' }],
        ['fingerprint', t.sftpFingerprint, { required: true, maxlength: 51, placeholder: 'SHA256:…', autocomplete: 'off' }],
        ['password', t.sftpPassword, { required: !connection, type: 'password', autocomplete: 'new-password' }]
    ];
    for (const [name, title, attrs] of names) {
        const input = el('input', { ...attrs, name });
        if (connection?.[name] !== undefined) input.value = connection[name];
        form.append(label(title, input));
    }
    const show = el('p', { role: 'status' });
    const test = textButton(t.checkSftp, guard(async () => {
        show.textContent = '';
        await api('/backups/sftp/test', {});
        show.textContent = t.sftpReady;
    }));
    test.disabled = !connection;
    const remove = textButton(t.clearSftp, guard(async () => {
        await api('/backups/sftp/settings', {}, { method: 'DELETE' });
        changed(t.saved);
        dialog.close();
    }));
    remove.hidden = !connection;
    form.append(el('p', { class: 'muted' }, t.sftpHint),
        el('div', { class: 'preview-actions' }, el('button', { type: 'submit', class: 'primary' }, t.save), test, remove), show);
    form.addEventListener('submit', guard(async event => {
        event.preventDefault();
        const value = Object.fromEntries(new FormData(form));
        value.port = form.elements.port.valueAsNumber;
        await api('/backups/sftp/settings', value, { method: 'PUT' });
        form.elements.password.value = '';
        changed(t.saved);
        dialog.close();
    }));
    content.append(form);
}

function dashboardDialog(title) {
    const dialog = el('dialog', { class: 'workspace-dialog dashboard-dialog' });
    const content = el('div');
    dialog.append(el('div', { class: 'dialog-heading' }, el('h2', {}, title),
        iconButton('close', t.close, () => dialog.close())), content);
    dialog.addEventListener('close', () => dialog.remove(), { once: true });
    document.body.append(dialog);
    dialog.showModal();
    return content;
}

function createImports(api, guard) {
    return {
        sources: async () => {
            const [sources, stats] = await Promise.all([api('/sources'), api('/statistics')]);
            const panel = dashboardDialog(t.sources);
            panel.append(el('p', {}, t.sourceCounts(stats)), el('p', {}, t.missingFileCount(stats.missingFiles)));
            if (!sources.length) panel.append(el('p', { class: 'muted' }, t.noBrowserSources));
            for (const entry of sources) {
                const progress = entry.progress;
                panel.append(el('section', { class: 'admin-entry' }, el('h3', {}, entry.source + ' · ' + entry.account),
                    el('p', {}, entry.connection), el('p', {}, t.savedChats(progress.saved || 0)),
                    el('p', {}, progress.reason || progress.archiveError || t.lastContact(dateText(entry.last_seen)))));
            }
        },
        imports: () => importPanel(api, dashboardDialog),
        submitImport: async event => {
            event.preventDefault();
            const form = event.currentTarget, file = form.elements.file.files[0], submit = form.querySelector('button[type=submit]');
            if (!file || file.size > 4 * 1024 ** 3) throw Error(t.importSize(byteText(4 * 1024 ** 3)));
            const progress = must('import-progress');
            submit.disabled = true;
            progress.textContent = t.importingOriginal(byteText(file.size));
            const request = new XMLHttpRequest();
            const cancel = textButton(tr('cancel'), () => request.abort());
            progress.after(cancel);
            try {
                const query = new URLSearchParams({ account: form.elements.account.value.trim(), name: file.name });
                query.set('operation', crypto.randomUUID());
                request.open('POST', '/api/import-file/' + encodeURIComponent(form.elements.source.value) + '?' + query);
                request.setRequestHeader('X-Archive-UI', '1');
                request.setRequestHeader('Content-Type', 'application/octet-stream');
                request.responseType = 'json';
                const saved = await new Promise((resolve, reject) => {
                    request.onload = () => request.status === 200 ? resolve(true) : reject(Error(request.response?.error || t.exportFailed));
                    request.onabort = () => resolve(false);
                    request.onerror = () => reject(Error(t.exportFailed));
                    request.send(file);
                });
                if (!saved) { progress.textContent = tr('cancelled'); return; }
                window.dispatchEvent(new CustomEvent('archive-import-finished'));
                progress.textContent = t.importBackground;
                must('import-dialog').close();
                await importPanel(api, dashboardDialog);
            } catch (reason) { progress.textContent = reason.message; }
            finally { cancel.remove(); submit.disabled = false; }
        }
    };
}

function createConnections(api, guard, changed) {
    const form = must('profile-form'), dialog = must('connections-dialog'), profiles = must('profile-list');
    const copy = textButton(t.copyExtensionAddress, guard(() => navigator.clipboard.writeText(location.origin)));
    const pairing = el('div', { class: 'pairing-requests' });
    profiles.before(copy, pairing);
    const groupAccess = (profile, library = false) => {
        const group = library ? 'libraries' : 'projects';
        const route = '/profiles/' + profile.id + '/' + group;
        const editor = el('details', {}, el('summary', {}, library ? t.libraryAccess : t.projectAccess));
        const fields = el('fieldset', {}, el('legend', {}, library ? t.allowedLibraries : t.allowedProjects));
        let loading = false;
        editor.addEventListener('toggle', guard(async () => {
            if (!editor.open || loading || editor.contains(fields)) return;
            loading = true;
            const [selected, projects] = await Promise.all([
                api(route), api(library ? '/workspace/libraries' : '/profiles/project-options')
            ]).finally(() => { loading = false; });
            const choices = projects.filter(project => !project.archived || selected.includes(project.id))
                .map(project => el('label', { class: 'choice-line' },
                    el('input', { type: 'checkbox', value: project.id, checked: selected.includes(project.id) }),
                    project.name + (project.archived ? ' · ' + t.archived : '')));
            if (!choices.length) choices.push(el('p', { class: 'muted' }, library ? t.noLibraryChoices : t.noProjectChoices));
            fields.append(...choices, textButton(t.saveProjectAccess, guard(async () => {
                const active = [...fields.querySelectorAll('input:checked')].map(input => input.value);
                await api(route, { [group]: active }, { method: 'PUT' });
                changed(library ? t.savedLibraryAccess : t.savedProjectAccess);
            })));
            editor.append(fields);
        }));
        return editor;
    };
    const renderPairing = async () => {
        const pending = await api('/pairing');
        const current = [...pairing.querySelectorAll('article')].map(node => node.dataset.id);
        if (pending.map(item => item.id).join() === current.join()) return;
        pairing.replaceChildren();
        for (const request of pending) {
            const choices = request.sources.map(source => {
                const input = el('input', { type: 'checkbox', value: source, checked: true });
                return el('label', { class: 'choice-line' }, input, source);
            });
            pairing.append(el('article', { class: 'admin-entry', 'data-id': request.id },
                el('h3', {}, t.extensionPairRequest), el('p', {}, request.origin + ' · ' + request.account), ...choices,
                textButton(t.pairSources, guard(async () => {
                    const sources = choices.flatMap(choice => [...choice.querySelectorAll(':checked')].map(input => input.value));
                    await api('/pairing/' + request.id + '/approve', { sources });
                    await refresh();
                })),
                textButton(t.decline, guard(async () => { await api('/pairing/' + request.id + '/reject', {}); await renderPairing(); }))));
        }
    };
    const refresh = async () => {
        const records = await api('/profiles');
        profiles.replaceChildren(...records.map(profile => el('div', { class: 'admin-entry' },
            el('strong', {}, profile.name + ' · ' + profile.kind), el('p', {}, profile.enabled ? t.enabled : t.disabled),
            profile.enabled && profile.kind === 'agent' ? groupAccess(profile) : null,
            profile.enabled && profile.kind === 'agent' ? groupAccess(profile,true) : null,
            profile.enabled ? textButton(t.disable, guard(async () => { await api('/profiles/' + profile.id + '/disable', {}); await refresh(); })) : null)));
        await renderPairing();
    };
    const token = must('new-token'), key = token.querySelector('textarea');
    form.addEventListener('submit', guard(async event => {
        event.preventDefault();
        const created = await api('/profiles', { name: form.elements.name.value, kind: form.elements.kind.value,
            readCollections: [...must('profile-collections').querySelectorAll('input:checked')].map(input => input.value),
            writeCollection: form.elements.writeCollection.value || null });
        key.value = created.token;
        token.hidden = false;
        must('client-config-result')?.remove();
        if (form.elements.kind.value === 'agent') {
            const client = await api('/client-config');
            const textarea = el('textarea', { readonly: true, 'aria-label': t.mcpSettings });
            textarea.value = JSON.stringify({ mcpServers: { 'alexish-archive': { command: client.executable, args: ['--mcp'],
                env: { ALEXISH_ARCHIVE_URL: client.url, ALEXISH_ARCHIVE_TOKEN: created.token } } } }, null, 2);
            token.append(el('details', { id: 'client-config-result' }, el('summary', {}, t.mcpSettings), textarea,
                textButton(t.copyMcpSettings, guard(() => navigator.clipboard.writeText(textarea.value)))));
        }
        await refresh();
    }));
    must('copy-token').addEventListener('click', guard(async () => {
        await navigator.clipboard.writeText(key.value);
        changed(t.keyCopied);
    }));
    let timer;
    dialog.addEventListener('close', () => {
        clearInterval(timer);
        key.value = '';
        token.hidden = true;
        must('client-config-result')?.remove();
    });
    return async () => {
        const collections = await api('/collections');
        must('profile-collections').replaceChildren(...collections.map(item => el('label', { class: 'choice-line' },
            el('input', { type: 'checkbox', value: item.id }), item.name)));
        form.elements.writeCollection.replaceChildren(option('', t.writingDisabled), ...collections.map(item => option(item.id, item.name)));
        await refresh();
        openDialog(dialog);
        timer = setInterval(guard(renderPairing), 4000);
    };
}
