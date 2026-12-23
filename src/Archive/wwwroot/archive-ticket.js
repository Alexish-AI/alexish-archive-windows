import { dateText, element as el, textButton } from './workspace-components.js';
import { modal } from './workspace-projects.js';
import { strings as t } from './workspace-strings.js';

export function archiveTicketButton(item, api) {
    return textButton(t.archiveTicketAccess, () => {
        const popup = modal(t.archiveTicketAccess);
        const path = '/workspace/archive/' + item.entity + '/' + item.id + '/tickets';
        const request = (route, body, method) => api(route, body, { method, signal: popup.signal });
        const list = el('div', { 'aria-live': 'polite' });
        const profile = el('select', { required: true, 'aria-label': t.archiveTicketProfile });
        const minutes = el('input', { type: 'number', required: true, min: 1, max: 60, value: 15, 'aria-label': t.archiveTicketMinutes });
        const submit = el('button', { type: 'submit', disabled: true }, t.archiveTicketIssue);
        const form = el('form', {}, el('label', {}, t.archiveTicketProfile, profile), el('label', {}, t.archiveTicketMinutes, minutes), submit);
        const render = async () => {
            const tickets = await request(path);
            list.replaceChildren(...tickets.map(ticket => el('p', {}, ticket.profileName + ' · ' + dateText(ticket.expiresAt), ' ',
                textButton(t.archiveTicketCopy, () => navigator.clipboard.writeText(ticket.id).catch(popup.showError)), ' ',
                textButton(t.archiveTicketRevoke, async () => {
                    try { await request(path + '/' + ticket.id, undefined, 'DELETE'); await render(); }
                    catch (error) { popup.showError(error); }
                }))));
        };
        form.addEventListener('submit', async event => {
            event.preventDefault();
            if (!form.reportValidity()) return;
            submit.disabled = true;
            popup.error.hidden = true;
            try {
                await request(path, { profileId: profile.value, minutes: minutes.valueAsNumber }, 'POST');
                await render();
            } catch (error) { popup.showError(error); }
            finally { submit.disabled = false; }
        });
        popup.dialog.append(el('p', { class: 'muted' }, t.archiveTicketHelp), form, list);
        popup.show();
        Promise.all([request('/profiles'), render()]).then(([profiles]) => {
            profile.replaceChildren(...profiles.filter(row => row.enabled && row.kind === 'agent')
                .map(row => el('option', { value: row.id }, row.name)));
            submit.disabled = !profile.options.length;
        }).catch(popup.showError);
    });
}
