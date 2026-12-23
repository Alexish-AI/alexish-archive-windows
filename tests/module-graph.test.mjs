// Static ES-module graph check for the 0.9.0 integration. It parses real
// import/export statements (not just file existence), resolves every local
// static import/re-export/dynamic literal import and verifies that every named
// and default import exists as an export of the target module. No browser,
// application instance, database or network is used.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const webRoot = path.join(root, 'src', 'Archive', 'wwwroot');

function walk(dir, result = []) {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
        const full = path.join(dir, entry.name);
        if (entry.isDirectory()) {
            if (entry.name === 'vendor') continue;
            walk(full, result);
        } else if (/\.(?:m?js)$/.test(entry.name)) result.push(full);
    }
    return result;
}

const clean = source => source
    .replace(/\/\*[\s\S]*?\*\//g, match => match.replace(/[^\n]/g, ' '))
    .replace(/(^|[^:\\])\/\/[^\n]*/g, (match, prefix) => prefix + ' '.repeat(match.length - prefix.length));

const modules = new Map();
function load(file) {
    if (modules.has(file)) return modules.get(file);
    const raw = fs.readFileSync(file, 'utf8');
    const source = clean(raw);
    const imports = [];
    const reExports = [];
    const dynamic = [];
    const exports = new Set();
    const stars = [];
    for (const match of source.matchAll(/\bimport\s+([^;]+?)\s+from\s*['"]([^'"]+)['"]/g))
        imports.push({ clause: match[1].trim(), specifier: match[2], raw: match[0] });
    for (const match of source.matchAll(/\bimport\s*['"]([^'"]+)['"]/g))
        imports.push({ clause: '', specifier: match[1], raw: match[0] });
    for (const match of source.matchAll(/\bexport\s+(\*|(?:\*\s+as\s+[A-Za-z_$][\w$]*)|(?:\{[^}]*\}))\s+from\s*['"]([^'"]+)['"]/g))
        reExports.push({ clause: match[1].trim(), specifier: match[2] });
    for (const match of source.matchAll(/\bimport\s*\(\s*['"]([^'"]+)['"]\s*\)/g)) dynamic.push(match[1]);
    if (/\bexport\s+default\b/.test(source)) exports.add('default');
    for (const match of source.matchAll(/\bexport\s+(?:async\s+)?(?:function|class|const|let|var)\s+([A-Za-z_$][\w$]*)/g))
        exports.add(match[1]);
    for (const match of source.matchAll(/\bexport\s*\{([^}]*)\}(?!\s*from\b)/g)) {
        for (const part of match[1].split(',')) {
            const item = part.trim();
            if (!item) continue;
            const alias = item.split(/\s+as\s+/);
            exports.add((alias[1] || alias[0]).trim());
        }
    }
    for (const match of source.matchAll(/\bexport\s+\*\s+from\s*['"]([^'"]+)['"]/g)) stars.push(match[1]);
    const module = { file, raw, source, imports, reExports, dynamic, exports, stars };
    modules.set(file, module);
    return module;
}

function resolveSpecifier(from, specifier) {
    if (!specifier.startsWith('.') && !specifier.startsWith('/')) return null;
    const cleanSpecifier = specifier.split(/[?#]/)[0];
    const base = cleanSpecifier.startsWith('/') ? path.join(webRoot, cleanSpecifier) : path.resolve(path.dirname(from), cleanSpecifier);
    const candidates = [base, base + '.js', base + '.mjs', path.join(base, 'index.js')];
    return candidates.find(candidate => fs.existsSync(candidate) && fs.statSync(candidate).isFile()) || null;
}

const exportCache = new Map();
function exportedNames(file, visiting = new Set()) {
    if (exportCache.has(file)) return exportCache.get(file);
    assert.equal(visiting.has(file), false, `circular re-export chain at ${file}`);
    visiting.add(file);
    const module = load(file);
    const names = new Set(module.exports);
    for (const match of module.source.matchAll(/\bexport\s+\*\s+as\s+([A-Za-z_$][\w$]*)\s+from\s*['"][^'"]+['"]/g)) names.add(match[1]);
    for (const { clause, specifier } of module.reExports) {
        const target = resolveSpecifier(file, specifier);
        if (!target) continue;
        if (clause === '*') {
            for (const name of exportedNames(target, visiting)) if (name !== 'default') names.add(name);
        } else if (clause.startsWith('{')) {
            for (const part of clause.slice(1, -1).split(',')) {
                const item = part.trim();
                if (!item) continue;
                const pieces = item.split(/\s+as\s+/);
                names.add((pieces[1] || pieces[0]).trim());
            }
        } else {
            const match = clause.match(/\*\s+as\s+([A-Za-z_$][\w$]*)/);
            if (match) names.add(match[1]);
        }
    }
    for (const specifier of module.stars) {
        const target = resolveSpecifier(file, specifier);
        if (target) for (const name of exportedNames(target, visiting)) if (name !== 'default') names.add(name);
    }
    visiting.delete(file);
    exportCache.set(file, names);
    return names;
}

const webModules = walk(webRoot);

test('the integrated web module graph has all local files and exported symbols', () => {
    const problems = [];
    let localImports = 0;
    for (const file of webModules) {
        const module = load(file);
        const all = [...module.imports.map(item => ({ ...item, kind: 'import' })), ...module.reExports.map(item => ({ ...item, kind: 're-export' }))];
        for (const entry of all) {
            const target = resolveSpecifier(file, entry.specifier);
            if (!target) {
                if (entry.specifier.startsWith('.') || entry.specifier.startsWith('/')) problems.push(`${path.relative(root, file)}: missing local module ${entry.specifier}`);
                continue;
            }
            localImports++;
            const names = exportedNames(target);
            if (entry.kind === 're-export') {
                if (entry.clause.startsWith('{')) {
                    for (const part of entry.clause.slice(1, -1).split(',')) {
                        const item = part.trim();
                        if (!item) continue;
                        const original = item.split(/\s+as\s+/)[0].trim();
                        if (!names.has(original)) problems.push(`${path.relative(root, file)}: re-export ${original} is missing from ${path.relative(root, target)}`);
                    }
                }
                continue;
            }
            const clause = entry.clause;
            const braces = clause.match(/\{([\s\S]*?)\}/);
            if (braces) {
                for (const part of braces[1].split(',')) {
                    const item = part.trim();
                    if (!item) continue;
                    const original = item.split(/\s+as\s+/)[0].trim();
                    if (!names.has(original)) problems.push(`${path.relative(root, file)}: import ${original} is missing from ${path.relative(root, target)}`);
                }
            }
            const withoutBraces = clause.replace(/\{[\s\S]*?\}/g, '').replace(/,/g, ' ').trim();
            const first = withoutBraces.split(/\s+/)[0];
            if (first && first !== '*' && !withoutBraces.includes('*')) {
                if (!names.has('default')) problems.push(`${path.relative(root, file)}: default import is missing from ${path.relative(root, target)}`);
            }
        }
        for (const specifier of module.dynamic) {
            const target = resolveSpecifier(file, specifier);
            if (!target) {
                if (specifier.startsWith('.') || specifier.startsWith('/')) problems.push(`${path.relative(root, file)}: missing dynamic import ${specifier}`);
            } else localImports++;
        }
    }
    assert.deepEqual(problems, []);
    assert.ok(localImports > 100, `expected a substantial module graph, got ${localImports} local imports`);
});

test('index.html references the integrated module, conflict/help/update styles and update UI stays imported', () => {
    const html = fs.readFileSync(path.join(webRoot, 'index.html'), 'utf8');
    for (const asset of ['workspace.css', 'import-conflicts.css', 'workspace-help.css', 'chat-view.css', 'workspace.js'])
        assert.ok(html.includes(asset), `index.html must reference ${asset}`);
    const settings = fs.readFileSync(path.join(webRoot, 'workspace-settings.js'), 'utf8');
    for (const symbol of ['createUpdatesPanel', 'createConflictEntry', 'LANGUAGES', 'resolveLanguage'])
        assert.match(settings, new RegExp('\\b' + symbol + '\\b'), `workspace-settings.js must keep ${symbol}`);
    const workspace = fs.readFileSync(path.join(webRoot, 'workspace.js'), 'utf8');
    for (const symbol of ['createHelpView', 'helpTrigger', 'effectiveLanguage', 'setLanguage'])
        assert.match(workspace, new RegExp('\\b' + symbol + '\\b'), `workspace.js must keep ${symbol}`);
});

test('every locale overlay is imported by the resolver and all ten catalog files are present', () => {
    const index = fs.readFileSync(path.join(webRoot, 'locales', 'index.js'), 'utf8');
    for (const file of ['ru.js', 'en.js', 'es.js', 'de.js', 'fr.js', 'pt-BR.js', 'zh-CN.js', 'ja.js', 'ko.js', 'ar.js']) {
        assert.ok(fs.existsSync(path.join(webRoot, 'locales', file)), `missing locale ${file}`);
        assert.ok(index.includes(`'./${file}'`), `locales/index.js must import ${file}`);
    }
});
