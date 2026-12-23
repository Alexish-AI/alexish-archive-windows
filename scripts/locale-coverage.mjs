// AA-090-locale coverage report. Run from anywhere:
//   node scripts/locale-coverage.mjs [--json] [--missing <code>]
// It compares explicit entries in every locale overlay with the English
// catalog leaf-by-leaf; entries filled by fallback are reported as missing,
// never as translated. No build, browser, network or user data is involved.
import { fileURLToPath, pathToFileURL } from 'node:url';
import path from 'node:path';

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, '../src/Archive/wwwroot/locales/index.js');
const { allCoverage, coverageFor, catalogFor } = await import(pathToFileURL(root).href);
const { LANGUAGES } = await import(pathToFileURL(path.join(path.dirname(root), 'languages.js')).href);

const args = process.argv.slice(2);
if (args.includes('--json')) {
    console.log(JSON.stringify(allCoverage(), null, 2));
} else if (args.includes('--missing')) {
    const code = args[args.indexOf('--missing') + 1];
    const report = coverageFor(code);
    const catalog = catalogFor(code);
    for (const key of report.missing) {
        let value = catalog;
        for (const part of key.split('.')) value = value?.[part];
        console.log(key + '\t' + (typeof value === 'function' ? value.toString() : JSON.stringify(value)));
    }
} else {
    console.log('| Код | Язык (самоназвание) | Направление | Переведено | Всего | Покрытие |');
    console.log('|---|---|---|---:|---:|---:|');
    for (const language of LANGUAGES) {
        const report = coverageFor(language.code);
        console.log(`| \`${language.code}\` | ${language.name} | ${language.dir} | ${report.translated} | ${report.total} | ${String(report.percent).replace('.', ',')}% |`);
    }
    console.log('\nПо областям (translated/total; missing — честный английский fallback):');
    console.log('| Код | ' + Object.keys(coverageFor('en').areas).join(' | ') + ' |');
    console.log('|---|' + Object.keys(coverageFor('en').areas).map(() => '---:').join('|') + '|');
    for (const language of LANGUAGES) {
        const report = coverageFor(language.code);
        console.log(`| \`${language.code}\` | ` + Object.keys(report.areas).map(name => `${report.areas[name].translated}/${report.areas[name].total}`).join(' | ') + ' |');
    }
    const problems = allCoverage().filter(report => report.invalid.length || report.extra.length);
    if (problems.length) {
        console.log('\nОшибки формата:');
        for (const report of problems) console.log(`- ${report.code}: invalid=${report.invalid.join(', ') || '—'}; extra=${report.extra.join(', ') || '—'}`);
        process.exitCode = 1;
    }
}
