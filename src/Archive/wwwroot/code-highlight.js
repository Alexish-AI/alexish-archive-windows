// Format the common fenced-code languages locally. All token text is
// inserted as text nodes, including markup and quoted URLs.
const aliases = { js: 'javascript', jsx: 'javascript', ts: 'javascript', tsx: 'javascript',
    py: 'python', cs: 'csharp', 'c#': 'csharp', bash: 'shell', sh: 'shell', ps1: 'shell',
    powershell: 'shell', yml: 'yaml', htm: 'html', xml: 'html', c: 'cpp', h: 'cpp' };
const keywords = {
    javascript: 'async await break case catch class const continue default delete do else export extends false finally for from function if import in instanceof let new null of return super switch this throw true try typeof undefined var void while yield interface type implements public private readonly',
    python: 'and as assert async await break case class continue def del elif else except False finally for from global if import in is lambda match None nonlocal not or pass raise return True try while with yield',
    csharp: 'abstract async await base bool break byte case catch class const continue default delegate do double else enum event false finally float for foreach get if in int interface internal is lock long namespace new null object out override private protected public readonly record ref return sealed set static string struct switch this throw true try using var virtual void while yield',
    cpp: 'auto bool break case catch char class const constexpr continue default delete do double else enum false float for if include int long namespace new nullptr private protected public return short signed sizeof static struct switch template this throw true try typedef typename union unsigned using void while',
    java: 'abstract boolean break byte case catch char class const continue default do double else enum extends false final finally float for if implements import instanceof int interface long new null package private protected public record return short static super switch this throw throws true try var void while',
    go: 'break case chan const continue default defer else fallthrough false for func go goto if import interface map nil package range return select struct switch true type var',
    rust: 'as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self static struct super trait true type unsafe use where while',
    shell: 'case do done elif else esac exit fi for function if in then while echo cd export local return set unset param foreach function begin process end true false',
    sql: 'all alter and as asc begin between by case commit create delete desc distinct drop else end exists false from group having in insert into is join left like limit not null offset on or order outer primary references returning right rollback select set table then true union unique update values when where with',
    json: 'true false null', yaml: 'true false null yes no', css: 'important inherit initial unset auto none',
    html: ''
};
const words = new Map(Object.entries(keywords).map(([name, list]) => [name, new Set(list.split(' '))]));
const comments = {
    python: '#[^\\r\\n]*', shell: '#[^\\r\\n]*', yaml: '#[^\\r\\n]*',
    sql: '--[^\\r\\n]*|/\\*[\\s\\S]*?\\*/', html: '<!--[\\s\\S]*?-->',
    css: '/\\*[\\s\\S]*?\\*/'
};
const grammar = new Map();
const literal = '"(?:\\\\[\\s\\S]|[^"\\\\])*"|\'(?:\\\\[\\s\\S]|[^\'\\\\])*\'|`(?:\\\\[\\s\\S]|[^`\\\\])*`';
const maximum = 24000;

export function highlightCode(body) {
    for (const code of body.querySelectorAll('pre > code[class*="language-"]')) {
        const label = [...code.classList].find(name => name.startsWith('language-')).slice(9).toLowerCase();
        const language = aliases[label] || label;
        const terms = words.get(language);
        const text = code.textContent;
        if (!terms || !text || text.length > maximum) continue;
        if (!grammar.has(language)) {
            const comment = comments[language] || '//[^\\r\\n]*|/\\*[\\s\\S]*?\\*/';
            const prefix = language === 'html' ? '|(?<tag><\\/?[A-Za-z][\\w:-]*)' : '';
            grammar.set(language, new RegExp(
                '(?<comment>' + comment + ')|(?<literal>' + literal + ')' + prefix +
                '|(?<number>\\b(?:0x[0-9a-fA-F]+|\\d+(?:\\.\\d+)?(?:[eE][+-]?\\d+)?)\\b)|(?<word>[A-Za-z_$][\\w$]*)', 'g'));
        }
        const result = document.createDocumentFragment();
        let start = 0;
        for (const token of text.matchAll(grammar.get(language))) {
            const { comment, literal, number, word, tag } = token.groups;
            const kind = comment ? 'comment' : literal ? 'string' : number ? 'number' : tag ? 'keyword' :
                terms.has(language === 'sql' ? word?.toLowerCase() : word) ? 'keyword' : null;
            if (!kind) continue;
            result.append(text.slice(start, token.index));
            const span = document.createElement('span');
            span.className = 'syntax-' + kind;
            span.textContent = token[0];
            result.append(span);
            start = token.index + token[0].length;
        }
        if (start) {
            result.append(text.slice(start));
            code.replaceChildren(result);
        }
    }
}
