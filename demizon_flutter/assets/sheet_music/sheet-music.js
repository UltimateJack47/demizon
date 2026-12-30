// Kreslení not v appce. Volby a zalamování jsou stejné jako na webu (Demizon.Mvc/wwwroot/js/sheet-music.js),
// shodu hlídá AppSheetMusicTests. Obyčejný skript, protože ES modul se z file:// nenačte, a bez novější
// syntaxe, kterou starší WebView nezná.
(function () {
    const STAFF_WIDTH = 740;
    const NARROW = 500;
    const MARGIN = 10;

    const sheet = document.getElementById('sheet');
    let content = null;
    let drawnStaff = 0;

    /** Volá ji appka (sheet_music_view.dart). Vrací, jestli se nakreslila aspoň jedna melodie. */
    window.showNotation = function (text, transpose) {
        content = { text: text, transpose: transpose };
        return draw(staffWidth());
    };

    // Otočení telefonu. Přiblížení prsty velikost okna nemění.
    window.addEventListener('resize', function () {
        if (!content || sheet.clientWidth === 0) return;
        const staff = staffWidth();
        if (staff !== drawnStaff) draw(staff);
    });

    /** Na úzké obrazovce se řádky zalomí podle šířky, jinak zůstanou tak, jak je autor zapsal. */
    function staffWidth() {
        const width = Math.floor(sheet.clientWidth);
        return width > 0 && width < NARROW ? width : STAFF_WIDTH;
    }

    function draw(staff) {
        drawnStaff = staff;
        // Prázdná stránka by odskočila na začátek a transpozice by ztratila místo, kde člověk čte.
        sheet.style.minHeight = sheet.offsetHeight + 'px';
        sheet.textContent = '';

        const options = {
            responsive: 'resize',
            oneSvgPerLine: true,
            visualTranspose: content.transpose,
            // Repetice na konci zalomeného řádku přesahuje osnovu, bez okraje by ji obrázek uřízl.
            staffwidth: staff - MARGIN,
            paddingleft: 0,
            paddingright: MARGIN,
        };
        if (staff < STAFF_WIDTH) options.wrap = { minSpacing: 1.5, maxSpacing: 2.7, preferredMeasuresPerLine: 4 };

        new ABCJS.TuneBook(content.text).tunes.forEach(function (_, index) {
            const paper = sheet.appendChild(document.createElement('div'));
            try {
                ABCJS.renderAbc(paper, content.text, Object.assign({ startingTune: index }, options));
            } catch (e) {
                console.warn('Sheet music was not drawn.', e);
                paper.textContent = 'Melodii ' + (index + 1) + ' se nepodařilo nakreslit.';
            }
        });
        sheet.style.minHeight = '';
        return sheet.querySelector('svg path') !== null;
    }
})();
