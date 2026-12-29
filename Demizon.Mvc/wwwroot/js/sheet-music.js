// Kreslení not z ABC notace. Volá se z Blazoru jako JS modul (SheetMusic.razor, NotationEditor.razor).
const LIBRARY = new URL('./vendor/abcjs/abcjs-basic-min.js?v=6.7.3', import.meta.url);
const STAFF_WIDTH = 740;
const NARROW = 500;
const MARGIN = 10;
const PREVIEW_DELAY = 300;
// Omylem vložený text jich dá tisíce a jejich výpis by zablokoval psaní.
const MAX_MESSAGES = 20;

let library = null;
const sheets = new Map();
const editors = new Map();

function loadLibrary() {
    library ??= new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = LIBRARY;
        script.onload = () => resolve();
        script.onerror = () => {
            library = null;
            script.remove();
            reject(new Error('abcjs was not loaded'));
        };
        document.head.append(script);
    });
    return library;
}

/** Nakreslí noty do prvku, který Blazor nechává prázdný. Vrací chyby zápisu jako čistý text. */
export async function show(target, text, transpose = 0) {
    let sheet = sheets.get(target);
    if (!sheet) {
        sheet = { observer: new ResizeObserver(() => redraw(target)) };
        sheets.set(target, sheet);
    }

    // Objekt je zároveň značka: novější volání ho vymění a starší pak nic nenakreslí.
    const content = sheet.content = { text, transpose };
    if (!text.trim()) {
        target.replaceChildren();
        return [];
    }

    try {
        await loadLibrary();
    } catch {
        if (sheet.content !== content) return [];
        target.textContent = 'Noty se nepodařilo načíst. Zkus obnovit stránku.';
        return [];
    }

    if (sheet.content !== content || sheets.get(target) !== sheet) return [];
    const messages = draw(target, sheet, staffFor(target));
    sheet.observer.observe(target);
    return messages;
}

export function hide(target) {
    sheets.get(target)?.observer.disconnect();
    sheets.delete(target);
}

/** Na úzké obrazovce se řádky zalomí podle šířky, jinak zůstanou tak, jak je autor zapsal. */
function staffFor(target) {
    const width = Math.floor(target.clientWidth);
    return width > 0 && width < NARROW ? width : STAFF_WIDTH;
}

function redraw(target) {
    const sheet = sheets.get(target);
    if (!sheet?.content.text.trim() || !window.ABCJS || target.clientWidth === 0) return;
    const staff = staffFor(target);
    if (staff !== sheet.staff) draw(target, sheet, staff);
}

function draw(target, sheet, staff) {
    const { text, transpose } = sheet.content;
    sheet.staff = staff;
    target.replaceChildren();

    const book = new ABCJS.TuneBook(text);
    const options = {
        responsive: 'resize',
        // Každý řádek ve vlastním svg, aby ho tisk nerozdělil mezi stránky.
        oneSvgPerLine: true,
        visualTranspose: transpose,
        // Repetice na konci zalomeného řádku přesahuje osnovu, bez okraje by ji obrázek uřízl.
        staffwidth: staff - MARGIN,
        paddingleft: 0,
        paddingright: MARGIN,
    };
    if (staff < STAFF_WIDTH) options.wrap = { minSpacing: 1.5, maxSpacing: 2.7, preferredMeasuresPerLine: 4 };

    const messages = [];
    book.tunes.forEach((tune, index) => {
        const paper = target.appendChild(document.createElement('div'));
        try {
            const [drawn] = ABCJS.renderAbc(paper, text, { ...options, startingTune: index });
            for (const warning of (drawn?.warnings ?? []).slice(0, MAX_MESSAGES - messages.length))
                messages.push(describe(warning, book, tune, text));
        } catch (e) {
            console.warn('Sheet music was not drawn.', e);
            const message = `Melodii ${index + 1} se nepodařilo nakreslit, zkontroluj zápis.`;
            paper.replaceChildren(message);
            messages.push(message);
        }
    });
    return messages;
}

/** abcjs vrací hlášku jako HTML a řádek počítá od začátku melodie i s direktivami před první z nich. */
function describe(warning, book, tune, text) {
    const plain = new DOMParser().parseFromString(warning, 'text/html').body.textContent;
    const before = text.slice(0, tune.startPos).split('\n').length - 1;
    const directives = book.header.split('\n').length - 1;
    return plain.replace(/^Music Line:(\d+):(\d+):/,
        (_, line, column) => `Řádek ${Number(line) + before - directives}, znak ${column}:`);
}

// Tisk z telefonu: papír je širší než obrazovka, zalomené řádky by na něm byly obří.
window.addEventListener('beforeprint', () => {
    for (const [target, sheet] of sheets)
        if (sheet.staff && sheet.staff !== STAFF_WIDTH) draw(target, sheet, STAFF_WIDTH);
});
window.addEventListener('afterprint', () => {
    for (const target of sheets.keys()) redraw(target);
});

/**
 * Editor. Text drží jen prohlížeč: kdyby se posílal při každém stisku, přepisovala by ho opožděná odpověď
 * serveru a dlouhý zápis by překročil limit zprávy SignalR. Server se dozví jen, jestli se text změnil.
 */
export function startEditing(textarea, preview, messages, text, dotNetRef) {
    const editor = { timer: 0, dirty: false };
    editors.set(textarea, editor);
    textarea.value = text;
    const original = textarea.value;

    const refresh = async () => {
        const typed = textarea.value;
        const found = await show(preview, typed);
        if (editors.get(textarea) !== editor || textarea.value !== typed) return;
        messages.replaceChildren(...found.map(message => {
            const line = document.createElement('div');
            line.textContent = message;
            return line;
        }));
    };
    editor.onInput = () => {
        const dirty = textarea.value !== original;
        if (dirty !== editor.dirty) {
            editor.dirty = dirty;
            dotNetRef.invokeMethodAsync('OnDirtyChanged', dirty);
        }
        clearTimeout(editor.timer);
        editor.timer = setTimeout(refresh, PREVIEW_DELAY);
    };
    textarea.addEventListener('input', editor.onInput);
    refresh();
}

/** Bajty, ne řetězec: Blazor je pošle po částech, takže na limitu zprávy SignalR nezáleží. Konec řádku
 *  na konci je navíc, prázdný proud .NET nepřijme a volání by viselo. */
export function read(textarea) {
    return new TextEncoder().encode(textarea.value + '\n');
}

export function stopEditing(textarea, preview) {
    const editor = editors.get(textarea);
    if (editor) {
        clearTimeout(editor.timer);
        textarea.removeEventListener('input', editor.onInput);
        editors.delete(textarea);
    }
    hide(preview);
}
