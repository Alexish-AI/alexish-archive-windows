import { element as el, textButton } from './workspace-components.js';
import { strings as t } from './workspace-strings.js';

const assets = '/vendor/pdfjs/';
let library;

export async function pdfPreview(id, signal) {
    library ??= import(assets + 'pdf.min.mjs').then(pdf => {
        pdf.GlobalWorkerOptions.workerSrc = assets + 'pdf.worker.min.mjs';
        return pdf;
    });
    const pdf = await library;
    signal.throwIfAborted();
    const task = pdf.getDocument({ url: '/api/workspace/pdf/' + id, disableStream: true, disableAutoFetch: true,
        isEvalSupported: false, enableXfa: false, useWasm: false, maxImageSize: 24_000_000,
        cMapUrl: assets + 'cmaps/', cMapPacked: true, standardFontDataUrl: assets + 'standard_fonts/',
        iccUrl: assets + 'iccs/', wasmUrl: assets + 'decoders/' });
    signal.addEventListener('abort', () => { task.destroy().catch(() => {}); }, { once: true });
    let doc;
    try { doc = await task.promise; }
    catch (error) {
        await task.destroy().catch(() => {});
        signal.throwIfAborted();
        return el('p', { class: 'muted' }, t.pdfUnavailable);
    }
    const canvas = el('canvas', { role: 'img', 'aria-label': t.pdfPage });
    const stage = el('div', { class: 'pdf-stage', tabindex: '0' }, canvas);
    const pageField = el('input', { type: 'number', min: 1, max: doc.numPages, value: 1, 'aria-label': t.pdfPage });
    const zoom = el('select', { 'aria-label': t.pdfZoom }, el('option', { value: 'fit' }, t.pdfFit),
        ...[50, 75, 100, 125, 150, 200].map(level => el('option', { value: level }, level + '%')));
    const status = el('p', { 'aria-live': 'polite', class: 'muted' });
    const found = el('div', { class: 'pdf-hits', 'aria-live': 'polite' });
    const query = el('input', { type: 'search', maxlength: 150, required: true, placeholder: t.pdfFind, 'aria-label': t.pdfFind });
    const search = el('form', { class: 'pdf-search' }, query, el('button', { type: 'submit' }, t.pdfFindAction));
    let current = 1, revision = 0, scan = 0, painting, displayed;
    const cached = new Map();

    function showFailure(error) {
        if (!signal.aborted && error.name !== 'RenderingCancelledException') status.textContent = t.pdfUnavailable;
    }

    async function render(number) {
        number = Math.max(1, Math.min(doc.numPages, Math.trunc(number) || current));
        current = number;
        const request = ++revision;
        const previous = painting;
        previous?.cancel();
        await previous?.promise.catch(() => {});
        if (signal.aborted || revision !== request) return;
        pageField.value = String(number);
        back.disabled = number <= 1;
        next.disabled = number >= doc.numPages;
        status.textContent = t.loading;
        const page = await doc.getPage(number);
        if (signal.aborted || revision !== request) return;
        if (displayed && page !== displayed) displayed.cleanup();
        displayed = page;
        const dimensions = page.getViewport({ scale: 1 });
        const preferred = zoom.value === 'fit' ? Math.min(1.5, (stage.clientWidth - 14) / dimensions.width) : Number(zoom.value) / 100;
        const scale = Math.max(0.005, Math.min(preferred, 5000 / dimensions.width, 5000 / dimensions.height,
            Math.sqrt(8_000_000 / (dimensions.width * dimensions.height))));
        const viewport = page.getViewport({ scale });
        const dpi = Math.min(window.devicePixelRatio || 1, 2, 5000 / viewport.width, 5000 / viewport.height,
            Math.sqrt(8_000_000 / (viewport.width * viewport.height)));
        canvas.width = Math.max(1, Math.ceil(viewport.width * dpi));
        canvas.height = Math.max(1, Math.ceil(viewport.height * dpi));
        canvas.style.width = Math.ceil(viewport.width) + 'px';
        canvas.style.height = Math.ceil(viewport.height) + 'px';
        canvas.setAttribute('aria-label', t.pdfPage + ' ' + number);
        const job = page.render({ canvas, viewport, transform: [dpi, 0, 0, dpi, 0, 0], annotationMode: pdf.AnnotationMode.DISABLE });
        painting = job;
        try { await job.promise; }
        finally { if (painting === job) painting = null; }
        if (revision === request) status.textContent = '';
    }

    const jump = number => render(number).catch(showFailure);
    const back = textButton(t.pdfPrevious, () => jump(current - 1));
    const next = textButton(t.pdfNext, () => jump(current + 1));
    pageField.addEventListener('change', () => jump(pageField.valueAsNumber));
    zoom.addEventListener('change', () => jump(current));

    const pageText = async number => {
        if (!cached.has(number)) {
            const page = await doc.getPage(number);
            const stream = page.streamTextContent().getReader();
            let text = '';
            try {
                while (text.length < 180_000 && !signal.aborted) {
                    const { value, done } = await stream.read();
                    if (done) break;
                    for (const item of value.items) if (typeof item.str === 'string') {
                        if (text.length >= 180_000) break;
                        text += item.str.slice(0, 180_000 - text.length) + ' ';
                    }
                }
            } finally { await stream.cancel().catch(() => {}); if (page !== displayed) page.cleanup(); }
            if (cached.size >= 24) cached.delete(cached.keys().next().value);
            cached.set(number, text.replace(/\s+/gu, ' '));
        }
        return cached.get(number);
    };

    search.addEventListener('submit', event => {
        event.preventDefault();
        const term = query.value.trim().replace(/\s+/gu, ' ').toLowerCase();
        if (!term) return;
        const request = ++scan;
        found.replaceChildren();
        const progress = el('p', { class: 'muted' });
        const stop = textButton(t.pdfStop, () => { scan++; stop.remove(); progress.textContent = t.pdfStopped; });
        found.append(progress, stop);
        (async () => {
            let count = 0;
            for (let number = 1; number <= doc.numPages; number++) {
                if (signal.aborted || request !== scan) return;
                progress.textContent = t.pdfFindAction + ' · ' + number + ' / ' + doc.numPages;
                const text = await pageText(number);
                if (signal.aborted || request !== scan) return;
                const at = text.toLowerCase().indexOf(term);
                if (at < 0) continue;
                count++;
                const excerpt = text.slice(Math.max(0, at - 35), at + term.length + 55);
                stop.before(textButton(t.pdfPage + ' ' + number + ' · ' + excerpt, () => jump(number)));
                if (count === 100) break;
            }
            stop.remove();
            progress.textContent = count ? t.pdfHits + ' ' + count : t.pdfNoHits;
        })().catch(error => { if (!signal.aborted && request === scan) { stop.remove(); showFailure(error); } });
    });

    const root = el('section', { class: 'pdf-preview' },
        el('div', { class: 'pdf-controls' }, back, pageField, el('span', {}, '/ ' + doc.numPages), next, zoom), search, found, stage, status);
    let width = 0;
    const resize = new ResizeObserver(entries => {
        const measured = Math.floor(entries[0].contentRect.width);
        if (measured <= 20 || measured === width || signal.aborted) return;
        const first = width === 0;
        width = measured;
        if (first || zoom.value === 'fit') jump(current);
    });
    resize.observe(stage);
    signal.addEventListener('abort', () => { resize.disconnect(); painting?.cancel(); }, { once: true });
    return root;
}
