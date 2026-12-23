import { element as el, textButton } from './workspace-components.js';
import { modal } from './workspace-projects.js';
import { strings as t } from './workspace-strings.js';

export function agentLanButton(api) {
    return textButton(t.agentLanTitle, () => {
        const popup = modal(t.agentLanTitle);
        const request = (body, method) => api('/agent-lan', body, { method, signal: popup.signal });
        const body = el('div', {}, el('p', {}, t.loading));
        popup.dialog.append(body);
        popup.show();
        async function render() {
            const state = await request();
            const available = state.addresses.length > 0;
            const address = el('select', { required: true, 'aria-label': t.agentLanAddress }, ...state.addresses.map(ip => el('option', { value: ip }, ip)));
            if (state.addresses.includes(state.address)) address.value = state.address;
            const port = el('input', { type: 'number', min: 1024, max: 65535, value: state.port, required: true, 'aria-label': t.agentLanPort });
            const submit = el('button', { type: 'submit', disabled: !available }, t.save);
            const renew = el('input', { type: 'checkbox' });
            const form = el('form', {}, el('label', {}, t.agentLanAddress, address), el('label', {}, t.agentLanPort, port),
                state.enabled ? el('label', { class: 'choice-line' }, renew, t.agentLanRenew) : null, submit);
            async function change(values) {
                popup.error.hidden = true;
                submit.disabled = true;
                try { await request(values, 'PUT'); await render(); }
                catch (error) { submit.disabled = !available; popup.showError(error); }
            }
            form.addEventListener('submit', event => {
                event.preventDefault();
                if (form.reportValidity()) change({ enabled: true, address: address.value, port: port.valueAsNumber, renew: renew.checked });
            });
            const content = [el('p', {}, state.active ? t.agentLanActive : state.enabled ? t.agentLanPending : t.agentLanOff),
                el('p', { class: 'muted' }, t.agentLanHelp), form];
            if (!available) content.push(el('p', {}, t.agentLanMissing));
            if (state.enabled) content.push(textButton(t.agentLanDisable, () => change({ enabled: false })));
            if (state.active) {
                const config = ['ALEXISH_ARCHIVE_URL=' + state.url, 'ALEXISH_ARCHIVE_TLS_SHA256=' + state.fingerprint].join('\n');
                content.push(el('details', {}, el('summary', {}, t.agentLanParameters),
                    el('pre', { class: 'raw' }, config),
                    textButton(t.agentLanCopy, () => navigator.clipboard.writeText(config).catch(popup.showError)),
                    textButton(t.agentLanCertificate, () => {
                        const url = URL.createObjectURL(new Blob([state.certificate], { type: 'application/x-pem-file' }));
                        const link = el('a', { href: url, download: 'alexish-archive.pem' });
                        link.click();
                        setTimeout(() => URL.revokeObjectURL(url), 1000);
                    })));
            }
            body.replaceChildren(...content);
        }
        render().catch(popup.showError);
    });
}
