// Compare the visible working revision with the saved original. Bound the LCS
// matrix so opening a chat with large edits cannot block the browser.
const exactLimit = 200000;
const words = value => Array.from(value.matchAll(/[\p{L}\p{N}\p{M}_]+|\s+|[^\s]/gu), match => ({
    value: match[0], start: match.index, end: match.index + match[0].length
}));

export function changedRanges(original, revision) {
    if (original === revision || !revision) return [];
    let first = 0;
    while (first < original.length && first < revision.length && original[first] === revision[first]) first++;
    // Keep an astral character whole even if the UTF-16 halves differ.
    if (first > 0 && /[\uD800-\uDBFF]/.test(revision[first - 1])) first--;
    let beforeEnd = original.length;
    let afterEnd = revision.length;
    while (beforeEnd > first && afterEnd > first && original[beforeEnd - 1] === revision[afterEnd - 1]) {
        beforeEnd--;
        afterEnd--;
    }
    if (afterEnd < revision.length && /[\uDC00-\uDFFF]/.test(revision[afterEnd])) {
        beforeEnd++;
        afterEnd++;
    }
    if (afterEnd <= first) return [];

    const remove = words(original.slice(first, beforeEnd));
    const add = words(revision.slice(first, afterEnd));
    if (!remove.length || (remove.length + 1) * (add.length + 1) > exactLimit) return [[first, afterEnd]];

    const width = add.length + 1;
    const table = new Uint16Array((remove.length + 1) * width);
    for (let from = remove.length - 1; from >= 0; from--) {
        for (let to = add.length - 1; to >= 0; to--) {
            const at = from * width + to;
            table[at] = remove[from].value === add[to].value ? table[at + width + 1] + 1 :
                Math.max(table[at + width], table[at + 1]);
        }
    }
    const ranges = [];
    let from = 0, to = 0;
    while (to < add.length) {
        const at = from * width + to;
        if (from < remove.length && remove[from].value === add[to].value &&
            table[at] === table[at + width + 1] + 1) { from++; to++; continue; }
        if (from < remove.length && table[at + width] >= table[at + 1]) { from++; continue; }
        const { start, end } = add[to++];
        const previous = ranges.at(-1);
        if (previous?.[1] === first + start) previous[1] = first + end;
        else ranges.push([first + start, first + end]);
    }
    return ranges;
}

// Use Markdown's visible text for comparison. Its hidden syntax (links, fences,
// table pipes) should not shift the matching offsets in the rendered document.
function visibleText(root) {
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT, {
        acceptNode(node) {
            if (node.parentElement?.closest('.katex')) return NodeFilter.FILTER_REJECT;
            return node.nodeType === Node.TEXT_NODE || node.classList?.contains('katex')
                ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_SKIP;
        }
    });
    let text = '';
    const nodes = [];
    while (walker.nextNode()) {
        const node = walker.currentNode;
        const formula = node.nodeType === Node.ELEMENT_NODE;
        const value = formula ? '␞' + (node.querySelector('annotation')?.textContent ?? node.textContent) + '␟' : node.data;
        nodes.push({ node, offset: text.length, length: value.length, formula });
        text += value;
    }
    return { text, nodes };
}

export function markRevision(originalBody, revisionBody) {
    const revision = visibleText(revisionBody);
    const ranges = changedRanges(visibleText(originalBody).text, revision.text);
    let next = 0;
    for (const { node, offset, length, formula } of revision.nodes) {
        let at = 0;
        const pieces = [];
        while (next < ranges.length && ranges[next][0] < offset + length) {
            const [start, end] = ranges[next];
            const left = Math.max(0, start - offset);
            const right = Math.min(length, end - offset);
            if (right > left && formula) node.classList.add('revision-addition');
            if (right > left && !formula) {
                if (left > at) pieces.push(document.createTextNode(node.data.slice(at, left)));
                const added = document.createElement('span');
                added.className = 'revision-addition';
                added.textContent = node.data.slice(left, right);
                pieces.push(added);
                at = right;
            }
            if (end > offset + length) break;
            next++;
        }
        if (!pieces.length) continue;
        if (at < node.length) pieces.push(document.createTextNode(node.data.slice(at)));
        node.replaceWith(...pieces);
    }
}
