// Reports the clicks of a signed-in member to the activity journal (ActivityRecorder.razor).
// Only the label of what was clicked, never the value of a field.

window.demizonActivity = {
    _recorder: null,
    _controls: 'button, a, summary, .mud-menu-item, [role="button"], [role="menuitem"], [role="tab"]',

    start(recorder) {
        // The capture phase on window comes before Blazor, so the click is recorded before what it causes.
        if (!this._recorder) {
            window.addEventListener('click', event => this._report(event.target), { capture: true, passive: true });
        }
        this._recorder = recorder;
    },

    _report(target) {
        try {
            const label = this._label(target);
            if (label && !this._isCircuitLost()) {
                this._recorder.invokeMethodAsync('RecordClick', label).catch(() => {});
            }
        } catch { /* the page must work without the journal */ }
    },

    // Blazor reports a call over a lost connection as an unhandled rejection that cannot be caught here, so it is not
    // even tried. Both elements are shown only while the circuit is down.
    _isCircuitLost() {
        return ['blazor-error-ui', 'components-reconnect-modal'].some(id => {
            const element = document.getElementById(id);
            return element && getComputedStyle(element).display !== 'none';
        });
    },

    _label(target) {
        // A click on the label of a switch comes again as a click on its input, so only the input counts.
        const toggle = target.closest('input[type="checkbox"], input[type="radio"]');
        // The days and months of a date picker are buttons, but they are the value of the field.
        const control = toggle ?? (target.closest('.mud-picker-container') ? null : target.closest(this._controls));
        if (!control) return null;

        const text = control.getAttribute('aria-label')
            || (toggle ? toggle.closest('label') : control)?.textContent.trim()
            || control.title;
        // The server shortens it further, after it has removed what an address in it must not reveal.
        return text?.replace(/\s+/g, ' ').slice(0, 1000);
    },
};
