import ru from './workspace-help-content-ru.js';
import en from './workspace-help-content-en.js';
import es from './workspace-help-content-es.js';
import de from './workspace-help-content-de.js';
import fr from './workspace-help-content-fr.js';
import ptBR from './workspace-help-content-pt-br.js';
import zhCN from './workspace-help-content-zh-cn.js';
import ja from './workspace-help-content-ja.js';
import ko from './workspace-help-content-ko.js';
import ar from './workspace-help-content-ar.js';

export const helpContent = {
    ru, en, es, de, fr,
    'pt-BR': ptBR, 'zh-CN': zhCN, ja, ko, ar
};

// Each section heading has one obvious place to start. The help module itself
// is not listed: F1 returns from help to the section it came from.
export const helpTopicForSection = {
    search: 'search',
    chats: 'chats',
    projects: 'projects',
    library: 'library',
    memory: 'memory',
    archive: 'archive',
    settings: 'settings'
};
