import { getState } from './queue.mjs';
import { captureConsentVersion, effectiveConnection, restrictedSources } from './collection-policy.mjs';
import { message, pageLanguage } from './locale.mjs';

const { locale, dir, t, english } = await pageLanguage(chrome.i18n?.getUILanguage?.() || navigator.language);
document.documentElement.lang = locale;
document.documentElement.dir = dir;
document.title = 'Alexish AI · ' + t('title');
for (const node of document.querySelectorAll('[data-message]')) node.textContent = t(node.dataset.message);
document.querySelector('#origin').textContent = location.origin;
const form = document.querySelector('form');
const status = document.querySelector('#status');
const select = form.elements.source;
const numbers = new Intl.NumberFormat(locale);
const policyNotice = () => restrictedSources.has(select.value) ? t('restrictedNotice', select.value) : '';
const errorText = error => error instanceof TypeError ? t('networkError') : error.message;
const russian = await (await fetch(new URL('./_locales/ru/messages.json', import.meta.url))).json();
function diagnostic(value) {
    if (!value) return '';
    const key = Object.keys(russian || {}).find(key => russian[key].message === value) ||
        Object.keys(english).find(key => english[key].message === value);
    if (key) return t(key);
    const http = /^(Архив: HTTP|Запрос не завершён:) (\d+)$/.exec(value);
    if (http) return t(http[1] === 'Архив: HTTP' ? 'archiveHttp' : 'requestFailed', http[2]);
    const httpEnglish = /^(Archive: HTTP|Request failed:) (\d+)$/.exec(value);
    if (httpEnglish) return t(httpEnglish[1] === 'Archive: HTTP' ? 'archiveHttp' : 'requestFailed', httpEnglish[2]);
    const account = /^([\w]+): аккаунт изменился; сбор новых данных остановлен$/.exec(value);
    if (account) return t('captureStopped', account[1]);
    const accountEnglish = /^([\w]+): the account changed and new capture stopped$/.exec(value);
    if (accountEnglish) return t('captureStopped', accountEnglish[1]);
    if (value === 'Другой аккаунт требует отдельного профиля браузера' || value === 'Сбор другого аккаунта требует отдельного профиля браузера' ||
        value === 'Another account requires a separate browser profile' || value === 'Collecting another account requires a separate browser profile')
        return t('separateProfile');
    // Worker diagnostics are internal Russian/English strings. Anything not
    // recognized above is lower-level technical text: show a friendly localized
    // message instead of leaking it to the user.
    return t('fallbackFormat');
}

function localArchive() {
    let url;
    try { url = new URL(form.elements.url.value); } catch { throw Error(t('localAddress')); }
    if (url?.protocol !== 'http:' || url.hostname !== '127.0.0.1') throw Error(t('localAddress'));
    return url.origin;
}

document.querySelector('#pair').onclick = async () => {
    try {
        const url = localArchive();
        const account = form.elements.account.value.trim();
        if (!account) throw Error(t('accountRequired'));
        const response = await fetch(url + '/api/pair/start', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ account, sources: [...select.options].map(option => option.value) })
        });
        if (!response.ok) throw Error(t('pairFailed', response.status));
        const result = await response.json();
        await chrome.storage.local.set({ pairing: { url, ticket: result.ticket }, pairingResult: russian ? message(russian, 'pairPending') : t('pairPending') });
        await refresh();
    } catch (error) { status.textContent = errorText(error); }
};

const stored = await chrome.storage.local.get(['connections', 'config']);
let connections = stored.connections || {};
if (stored.config && !connections.ChatGPT) connections.ChatGPT = stored.config;

function populate() {
    const connection = effectiveConnection(select.value, connections[select.value]) || { account: t('defaultAccount') };
    const restricted = restrictedSources.has(select.value);
    form.elements.initialHistory.disabled = restricted;
    document.querySelector('#capture-consent').hidden = !restricted;
    form.elements.captureConsent.checked = connection.captureConsentVersion === captureConsentVersion;
    document.querySelector('#collection-notice').textContent = policyNotice();
    for (const name of ['url', 'token', 'account', 'enabled', 'initialHistory']) {
        const field = form.elements[name];
        if (field.type === 'checkbox') field.checked = !!connection[name];
        else field.value = connection[name] || '';
    }
    refresh();
}

select.onchange = populate;
form.onsubmit = async event => {
    event.preventDefault();
    try {
        const source = select.value;
        const restricted = restrictedSources.has(source);
        const enabled = form.elements.enabled.checked;
        const consent = form.elements.captureConsent.checked;
        if (restricted && enabled && !consent) throw Error(t('consentRequired'));
        const url = localArchive(), token = form.elements.token.value, account = form.elements.account.value.trim();
        if (!account) throw Error(t('accountRequired'));
        const response = await fetch(url + '/api/collector/collections', { headers: { Authorization: 'Bearer ' + token } });
        if (!response.ok) throw Error(t('keyError'));
        const collection = (await response.json()).find(item => item.name === source);
        if (!collection) throw Error(t('collectionDenied', source));
        const old = connections[source], state = await getState();
        if (old && old.account !== account && (state?.sources?.[source]?.saved ||
            state?.queue?.some(task => (task.source || 'ChatGPT') === source))) throw Error(t('separateProfile'));
        connections[source] = {
            url, token, collection: collection.id, account, enabled,
            initialHistory: !restricted && form.elements.initialHistory.checked,
            captureConsentVersion: restricted && consent ? captureConsentVersion : undefined,
            boundIdentity: old?.boundIdentity, identityBlocked: old?.identityBlocked
        };
        await chrome.storage.local.set({ connections });
        await chrome.runtime.sendMessage({ type: 'start' });
        await refresh();
    } catch (error) { status.textContent = errorText(error); }
};

document.querySelector('#resume').onclick = async () => {
    try {
        const reply = await chrome.runtime.sendMessage({ type: 'resume', source: select.value });
        if (reply?.error) status.textContent = diagnostic(reply.error);
        else await refresh();
    } catch (error) { status.textContent = errorText(error); }
};

async function refresh() {
    try {
        await chrome.runtime.sendMessage({ type: 'pair-poll' });
        const local = await chrome.storage.local.get(['pairingResult', 'connections']);
        if (local.connections) connections = local.connections;
        const reply = await chrome.runtime.sendMessage({ type: 'status' });
        const state = reply?.state?.sources?.[select.value];
        const details = state ? [
            t('sourceStatus', select.value),
            t('savedChats', numbers.format(state.saved), numbers.format(state.total ?? state.discovered ?? 0),
                t(state.enumerated ? 'enumerated' : 'discovered')),
            t('pendingFiles', numbers.format(state.filesPending || 0)), t('queued', numbers.format(reply.queued || 0)),
            diagnostic(state.reason) || t('noLimits'),
            state.pausedUntil > Date.now() ? t('pausedUntil', new Date(state.pausedUntil).toLocaleString(locale)) : '',
            diagnostic(reply.archiveError), diagnostic(reply.captureError)
        ].filter(Boolean).join('\n') : t('notStarted');
        status.textContent = [policyNotice(), diagnostic(local.pairingResult), details].filter(Boolean).join('\n\n');
    } catch (error) { status.textContent = errorText(error); }
}

populate();
setInterval(refresh, 5000);
