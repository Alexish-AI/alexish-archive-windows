// Strings owned by the built-in help center. The language codes resolve
// through the shared web locale contract; help keeps its own UI strings and
// content catalogs so it stays independent of the workspace dictionaries.
import { canonicalLanguage } from './locales/languages.js';

export const HELP_LOCALES = ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar'];

const ui = {
    ru: {
        title: 'Помощь', contents: 'Оглавление', searchLabel: 'Поиск по справке',
        searchPlaceholder: 'Что вы хотите сделать?', clearSearch: 'Очистить поиск',
        searchStatus: 'Найдено тем: {count}', searchNone: 'Ничего не найдено',
        noResultsTitle: 'Инструкция не найдена', noResultsText: 'Попробуйте другое слово или очистите поиск.',
        noResultsToc: 'Подходящих тем нет', backTo: 'Вернуться к разделу «{section}»',
        backAria: 'Вернуться в предыдущий раздел', openHelp: 'Справка по разделу «{section}» (F1)',
        article: 'Текст справки', previousTopic: 'Предыдущая тема', nextTopic: 'Следующая тема',
        steps: 'Пошагово', note: 'Важно', position: 'Тема {current} из {total}'
    },
    en: {
        title: 'Help', contents: 'Contents', searchLabel: 'Search help',
        searchPlaceholder: 'What do you want to do?', clearSearch: 'Clear search',
        searchStatus: 'Matching topics: {count}', searchNone: 'Nothing found',
        noResultsTitle: 'No matching instructions', noResultsText: 'Try another word or clear the search.',
        noResultsToc: 'No matching topics', backTo: 'Back to “{section}”',
        backAria: 'Return to the previous section', openHelp: 'Help for the “{section}” section (F1)',
        article: 'Help topic', previousTopic: 'Previous topic', nextTopic: 'Next topic',
        steps: 'Step by step', note: 'Good to know', position: 'Topic {current} of {total}'
    },
    es: {
        title: 'Ayuda', contents: 'Contenido', searchLabel: 'Buscar en la ayuda',
        searchPlaceholder: '¿Qué quieres hacer?', clearSearch: 'Borrar búsqueda',
        searchStatus: 'Temas encontrados: {count}', searchNone: 'No se encontró nada',
        noResultsTitle: 'No hay instrucciones coincidentes', noResultsText: 'Prueba con otra palabra o borra la búsqueda.',
        noResultsToc: 'No hay temas coincidentes', backTo: 'Volver a «{section}»',
        backAria: 'Volver a la sección anterior', openHelp: 'Ayuda de la sección «{section}» (F1)',
        article: 'Texto de ayuda', previousTopic: 'Tema anterior', nextTopic: 'Tema siguiente',
        steps: 'Paso a paso', note: 'Ten en cuenta', position: 'Tema {current} de {total}'
    },
    de: {
        title: 'Hilfe', contents: 'Inhalt', searchLabel: 'Hilfe durchsuchen',
        searchPlaceholder: 'Was möchtest du tun?', clearSearch: 'Suche löschen',
        searchStatus: 'Gefundene Themen: {count}', searchNone: 'Nichts gefunden',
        noResultsTitle: 'Keine passende Anleitung', noResultsText: 'Versuche ein anderes Wort oder lösche die Suche.',
        noResultsToc: 'Keine passenden Themen', backTo: 'Zurück zu „{section}“',
        backAria: 'Zum vorherigen Bereich zurückkehren', openHelp: 'Hilfe zum Bereich „{section}“ (F1)',
        article: 'Hilfetext', previousTopic: 'Vorheriges Thema', nextTopic: 'Nächstes Thema',
        steps: 'Schritt für Schritt', note: 'Gut zu wissen', position: 'Thema {current} von {total}'
    },
    fr: {
        title: 'Aide', contents: 'Sommaire', searchLabel: 'Rechercher dans l’aide',
        searchPlaceholder: 'Que voulez-vous faire ?', clearSearch: 'Effacer la recherche',
        searchStatus: 'Sujets trouvés : {count}', searchNone: 'Aucun résultat',
        noResultsTitle: 'Aucune instruction correspondante', noResultsText: 'Essayez un autre mot ou effacez la recherche.',
        noResultsToc: 'Aucun sujet correspondant', backTo: 'Revenir à « {section} »',
        backAria: 'Revenir à la section précédente', openHelp: 'Aide de la section « {section} » (F1)',
        article: 'Texte de l’aide', previousTopic: 'Sujet précédent', nextTopic: 'Sujet suivant',
        steps: 'Étape par étape', note: 'Bon à savoir', position: 'Sujet {current} sur {total}'
    },
    'pt-BR': {
        title: 'Ajuda', contents: 'Sumário', searchLabel: 'Pesquisar na ajuda',
        searchPlaceholder: 'O que você quer fazer?', clearSearch: 'Limpar pesquisa',
        searchStatus: 'Temas encontrados: {count}', searchNone: 'Nada encontrado',
        noResultsTitle: 'Nenhuma instrução correspondente', noResultsText: 'Tente outra palavra ou limpe a pesquisa.',
        noResultsToc: 'Nenhum tema correspondente', backTo: 'Voltar para «{section}»',
        backAria: 'Voltar à seção anterior', openHelp: 'Ajuda da seção «{section}» (F1)',
        article: 'Texto da ajuda', previousTopic: 'Tema anterior', nextTopic: 'Próximo tema',
        steps: 'Passo a passo', note: 'Vale saber', position: 'Tema {current} de {total}'
    },
    'zh-CN': {
        title: '帮助', contents: '目录', searchLabel: '搜索帮助',
        searchPlaceholder: '你想做什么？', clearSearch: '清除搜索',
        searchStatus: '匹配主题：{count}', searchNone: '未找到内容',
        noResultsTitle: '没有匹配的说明', noResultsText: '请换一个词，或清除搜索。',
        noResultsToc: '没有匹配的主题', backTo: '返回“{section}”',
        backAria: '返回上一个分区', openHelp: '打开“{section}”分区的帮助（F1）',
        article: '帮助正文', previousTopic: '上一个主题', nextTopic: '下一个主题',
        steps: '操作步骤', note: '提示', position: '第 {current} 个主题，共 {total} 个'
    },
    ja: {
        title: 'ヘルプ', contents: '目次', searchLabel: 'ヘルプを検索',
        searchPlaceholder: '何をしたいですか？', clearSearch: '検索をクリア',
        searchStatus: '該当するトピック：{count}', searchNone: '見つかりませんでした',
        noResultsTitle: '該当する説明がありません', noResultsText: '別の言葉で検索するか、検索をクリアしてください。',
        noResultsToc: '該当するトピックはありません', backTo: '「{section}」に戻る',
        backAria: '前のセクションに戻る', openHelp: '「{section}」のヘルプを開く（F1）',
        article: 'ヘルプ本文', previousTopic: '前のトピック', nextTopic: '次のトピック',
        steps: '手順', note: '補足', position: '{total} 件中 {current} 件目のトピック'
    },
    ko: {
        title: '도움말', contents: '목차', searchLabel: '도움말 검색',
        searchPlaceholder: '무엇을 하시겠어요?', clearSearch: '검색 지우기',
        searchStatus: '일치하는 항목: {count}', searchNone: '찾을 수 없습니다',
        noResultsTitle: '일치하는 설명이 없습니다', noResultsText: '다른 단어로 검색하거나 검색을 지우세요.',
        noResultsToc: '일치하는 항목이 없습니다', backTo: '‘{section}’(으)로 돌아가기',
        backAria: '이전 섹션으로 돌아가기', openHelp: '‘{section}’ 섹션 도움말 (F1)',
        article: '도움말 본문', previousTopic: '이전 항목', nextTopic: '다음 항목',
        steps: '단계별 안내', note: '알아두기', position: '전체 {total}개 중 {current}번째 항목'
    },
    ar: {
        title: 'المساعدة', contents: 'الفهرس', searchLabel: 'ابحث في المساعدة',
        searchPlaceholder: 'ماذا تريد أن تفعل؟', clearSearch: 'مسح البحث',
        searchStatus: 'الموضوعات المطابقة: {count}', searchNone: 'لم يتم العثور على شيء',
        noResultsTitle: 'لا توجد تعليمات مطابقة', noResultsText: 'جرّب كلمة أخرى أو امسح البحث.',
        noResultsToc: 'لا توجد موضوعات مطابقة', backTo: 'العودة إلى «{section}»',
        backAria: 'العودة إلى القسم السابق', openHelp: 'مساعدة قسم «{section}» (F1)',
        article: 'نص المساعدة', previousTopic: 'الموضوع السابق', nextTopic: 'الموضوع التالي',
        steps: 'خطوة بخطوة', note: 'معلومة مفيدة', position: 'الموضوع {current} من {total}'
    }
};

const sectionNames = {
    ru: { search: 'Поиск', chats: 'Чаты', projects: 'Проекты', library: 'Библиотека', memory: 'Память', archive: 'Архив', settings: 'Настройки', help: 'Помощь' },
    en: { search: 'Search', chats: 'Chats', projects: 'Projects', library: 'Library', memory: 'Memory', archive: 'Archive', settings: 'Settings', help: 'Help' },
    es: { search: 'Búsqueda', chats: 'Chats', projects: 'Proyectos', library: 'Biblioteca', memory: 'Memoria', archive: 'Archivo', settings: 'Ajustes', help: 'Ayuda' },
    de: { search: 'Suche', chats: 'Chats', projects: 'Projekte', library: 'Bibliothek', memory: 'Gedächtnis', archive: 'Archiv', settings: 'Einstellungen', help: 'Hilfe' },
    fr: { search: 'Recherche', chats: 'Discussions', projects: 'Projets', library: 'Bibliothèque', memory: 'Mémoire', archive: 'Archives', settings: 'Paramètres', help: 'Aide' },
    'pt-BR': { search: 'Busca', chats: 'Conversas', projects: 'Projetos', library: 'Biblioteca', memory: 'Memória', archive: 'Arquivo', settings: 'Configurações', help: 'Ajuda' },
    'zh-CN': { search: '搜索', chats: '对话', projects: '项目', library: '资料库', memory: '记忆', archive: '归档', settings: '设置', help: '帮助' },
    ja: { search: '検索', chats: 'チャット', projects: 'プロジェクト', library: 'ライブラリ', memory: 'メモリ', archive: 'アーカイブ', settings: '設定', help: 'ヘルプ' },
    ko: { search: '검색', chats: '채팅', projects: '프로젝트', library: '라이브러리', memory: '메모리', archive: '아카이브', settings: '설정', help: '도움말' },
    ar: { search: 'البحث', chats: 'المحادثات', projects: 'المشاريع', library: 'المكتبة', memory: 'الذاكرة', archive: 'الأرشيف', settings: 'الإعدادات', help: 'المساعدة' }
};

// Language tags use the same canonicalization as /api/language and the web
// catalogs (including pt-PT -> pt-BR and zh-Hans -> zh-CN); anything
// unsupported falls back to English for both the interface and instructions.
export function helpLocale(raw) {
    return canonicalLanguage(raw) ?? 'en';
}

export function helpText(locale, key, values = {}) {
    const template = ui[locale]?.[key] ?? ui.en[key] ?? key;
    return template.replace(/\{(\w+)\}/g, (match, name) => Object.hasOwn(values, name) ? String(values[name]) : match);
}

export function helpSectionName(locale, id) {
    return sectionNames[locale]?.[id] ?? sectionNames.en[id] ?? id;
}
