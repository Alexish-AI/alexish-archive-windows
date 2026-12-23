import { element as el } from './workspace-components.js';
import { strings as t } from './workspace-strings.js';

export async function denialChoices(path, { request, api, guard }) {
    const profiles = await request(path);
    if (!profiles.length) return el('p', { class: 'muted' }, t.chatAgentDenialsEmpty);
    return el('div', {}, ...profiles.map(profile => {
        const input = el('input', { type: 'checkbox', checked: profile.denied });
        input.addEventListener('change', guard(async () => {
            input.disabled = true;
            const denied = input.checked;
            try { await api(path + '/' + profile.id, { denied }, { method: 'PUT' }); }
            catch (error) { input.checked = !denied; throw error; }
            finally { input.disabled = false; }
        }));
        return el('label', { class: 'choice-line' }, input, profile.name);
    }));
}
