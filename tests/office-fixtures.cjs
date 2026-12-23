const { crc32 } = require('node:zlib');

const rel = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships';
const pack = 'http://schemas.openxmlformats.org/package/2006/relationships';
const word = 'http://schemas.openxmlformats.org/wordprocessingml/2006/main';
const xl = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main';
const ppt = 'http://schemas.openxmlformats.org/presentationml/2006/main';
const drawing = 'http://schemas.openxmlformats.org/drawingml/2006/main';
const relation = (id, type, target, external = false) =>
    `<Relationship Id="${id}" Type="${rel}/${type}" Target="${target}"${external ? ' TargetMode="External"' : ''}/>`;
const links = (...entries) => `<Relationships xmlns="${pack}">${entries.join('')}</Relationships>`;

function zip(entries) {
    const body = [], directory = [];
    let position = 0;
    for (const [file, text] of Object.entries(entries)) {
        const name = Buffer.from(file), data = Buffer.from(text);
        const local = Buffer.alloc(30), central = Buffer.alloc(46);
        local.writeUInt32LE(0x04034b50, 0);
        local.writeUInt16LE(20, 4);
        local.writeUInt32LE(crc32(data), 14);
        local.writeUInt32LE(data.length, 18);
        local.writeUInt32LE(data.length, 22);
        local.writeUInt16LE(name.length, 26);
        central.writeUInt32LE(0x02014b50, 0);
        central.writeUInt16LE(20, 4);
        local.copy(central, 6, 4, 28);
        central.writeUInt32LE(position, 42);
        body.push(local, name, data);
        directory.push(central, name);
        position += local.length + name.length + data.length;
    }
    const index = Buffer.concat(directory), end = Buffer.alloc(22);
    end.writeUInt32LE(0x06054b50, 0);
    end.writeUInt16LE(directory.length / 2, 8);
    end.writeUInt16LE(directory.length / 2, 10);
    end.writeUInt32LE(index.length, 12);
    end.writeUInt32LE(position, 16);
    return Buffer.concat([...body, index, end]);
}

function office(format, main, entries) {
    const mime = 'application/vnd.openxmlformats-officedocument.' + format;
    return { mime, bytes: zip({
        '[Content_Types].xml': '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">' +
            '<Default Extension="xml" ContentType="application/xml"/>' +
            '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>' +
            `<Override PartName="/${main}" ContentType="${mime}.main+xml"/></Types>`,
        '_rels/.rels': links(relation('rId1', 'officeDocument', main)), ...entries
    }) };
}

const docType = 'wordprocessingml.document';
const docPart = 'word/document.xml';
const paragraph = text => `<w:p><w:r><w:t>${text}</w:t></w:r></w:p>`;
const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j7v0AAAAASUVORK5CYII=','base64');
const doc = office(docType, docPart, {
    [docPart]: `<w:document xmlns:w="${word}" xmlns:r="${rel}" xmlns:a="${drawing}"><w:body>` +
        '<w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>План маршрута</w:t></w:r></w:p>' +
        '<w:p><w:hyperlink r:id="external"><w:r><w:rPr><w:b/><w:i/><w:u w:val="single"/></w:rPr><w:t>Текст внешней ссылки</w:t></w:r></w:hyperlink>' +
        '<w:r><w:t> &lt;img src=x onerror=window.officeRan=true&gt;</w:t></w:r></w:p>' +
        '<w:p><w:r><w:drawing><a:blip r:embed="saved"/><a:blip r:link="remoteImage"/></w:drawing></w:r></w:p>' +
        '<w:tbl><w:tr><w:tc>' + paragraph('Северный участок') + '</w:tc><w:tc>' + paragraph('42 км') + '</w:tc></w:tr></w:tbl>' +
        '</w:body></w:document>',
    'word/_rels/document.xml.rels': links(relation('external', 'hyperlink', 'https://example.invalid/office', true),
        relation('saved', 'image', 'media/fixture.png'), relation('remoteImage', 'image', 'https://example.invalid/remote.png', true)),
    'word/media/fixture.png': png
});

const bookPart = 'xl/workbook.xml', bookType = 'spreadsheetml.sheet';
const sheet = cells => `<worksheet xmlns="${xl}"><sheetData>${cells}</sheetData></worksheet>`;
const book = office(bookType, bookPart, {
    [bookPart]: `<workbook xmlns="${xl}" xmlns:r="${rel}"><sheets>` +
        '<sheet name="Наблюдения" r:id="actual"/><sheet name="Черновик" r:id="draft"/>' +
        '<sheet name="Скрытый лист" r:id="hidden" state="veryHidden"/><sheet name="Внешний лист" r:id="remote"/>' +
        '</sheets></workbook>',
    'xl/_rels/workbook.xml.rels': links(relation('actual', 'worksheet', '/xl/worksheets/other.xml'),
        relation('draft', 'worksheet', 'worksheets/sheet7.xml'), relation('hidden', 'worksheet', 'worksheets/hidden.xml'),
        relation('remote', 'worksheet', 'https://example.invalid/office', true), relation('shared', 'sharedStrings', 'strings.xml')),
    'xl/strings.xml': `<sst xmlns="${xl}"><si><r><t>Точка </t></r><r><t>А</t></r></si></sst>`,
    'xl/worksheets/other.xml': sheet('<row r="2"><c r="A2" t="s"><v>0</v></c>' +
        '<c r="C2"><f>WEBSERVICE("https://example.invalid/formula")</f><v>42</v></c></row>' +
        Array.from({length:64},(_,i)=>'<row r="'+(i+3)+'"><c r="A'+(i+3)+'"><v>'+(i+3)+'</v></c></row>').join('')),
    'xl/worksheets/sheet7.xml': sheet('<row><c r="A1" t="inlineStr"><is><t>Контрольная точка</t></is></c><c r="B1" t="b"><v>1</v></c></row>'),
    'xl/worksheets/hidden.xml': sheet('<row><c r="A1" t="inlineStr"><is><t>Скрытое значение</t></is></c></row>')
});

const slidePart = 'ppt/presentation.xml', slideType = 'presentationml.presentation';
const slide = text => `<p:sld xmlns:p="${ppt}" xmlns:a="${drawing}"><p:cSld><p:spTree>` +
    `<p:sp><p:txBody><a:p><a:r><a:t>${text}</a:t></a:r></a:p></p:txBody></p:sp>` +
    '</p:spTree></p:cSld></p:sld>';
const slides = office(slideType, slidePart, {
    [slidePart]: `<p:presentation xmlns:p="${ppt}" xmlns:r="${rel}"><p:sldIdLst>` +
        '<p:sldId r:id="first"/><p:sldId r:id="last"/></p:sldIdLst></p:presentation>',
    'ppt/_rels/presentation.xml.rels': links(relation('first', 'slide', 'slides/slide8.xml'), relation('last', 'slide', 'slides/slide2.xml')),
    'ppt/slides/slide8.xml': slide('Первый слайд маршрута'), 'ppt/slides/slide2.xml': slide('Последний слайд маршрута')
});

const long = office(docType, docPart, {
    [docPart]: `<w:document xmlns:w="${word}"><w:body>${paragraph('А'.repeat(6100) + 'КОНЕЦ')}</w:body></w:document>`
});
const blocked = office(docType, docPart, {
    [docPart]: `<!DOCTYPE document SYSTEM "https://example.invalid/document.dtd"><w:document xmlns:w="${word}"><w:body/></w:document>`
});
const valid = { 'план-маршрута.docx': doc, 'наблюдения.xlsx': book, 'точки-маршрута.pptx': slides };
const extra = { 'длинный-документ.docx': long, 'недоступный-документ.docx': blocked };

async function seedOffice(upload, message, includeExtra) {
    const fixtures = includeExtra ? { ...valid, ...extra } : valid;
    const ids = {};
    for (const [index, [name, { mime, bytes }]] of Object.entries(fixtures).entries())
        ids[name] = (await upload(message, name, 'office-fixture-image-' + index, mime, bytes)).id;
    return ids;
}

module.exports = { seedOffice, valid };
