// Shared styled tooltip for FEP bar segments and pills (cookbook).
// Any element with data-ft-stat gets a designed hover card instead of the native title.
// Pure DOM event delegation: survives Blazor re-renders, one floating element for the page.
(function () {
    let tip = null;
    let activeEl = null;

    function ensureTip() {
        if (!tip) {
            tip = document.createElement('div');
            tip.className = 'fep-tt';
            document.body.appendChild(tip);
        }
        return tip;
    }

    function hide() {
        activeEl = null;
        if (tip) {
            tip.classList.remove('fep-tt-show');
        }
    }

    document.addEventListener('mouseover', function (e) {
        const el = e.target && e.target.closest ? e.target.closest('[data-ft-stat]') : null;
        if (!el) {
            hide();
            return;
        }
        if (el === activeEl && tip && tip.classList.contains('fep-tt-show')) {
            return;
        }
        activeEl = el;

        const t = ensureTip();
        const d = el.dataset;
        const tier2 = d.ftTier === '2';

        t.textContent = '';

        const head = document.createElement('div');
        head.className = 'fep-tt-head';

        const dot = document.createElement('span');
        dot.className = 'fep-tt-dot';
        dot.style.backgroundColor = d.ftColor || '#ccc';
        head.appendChild(dot);

        const name = document.createElement('span');
        name.className = 'fep-tt-name';
        name.textContent = (d.ftStat || '') + (tier2 ? '' : ' +1');
        head.appendChild(name);

        if (tier2) {
            const t2 = document.createElement('span');
            t2.className = 'fep-tt-t2';
            t2.textContent = '+2';
            head.appendChild(t2);
        }

        t.appendChild(head);

        const body = document.createElement('div');
        body.className = 'fep-tt-body';
        body.textContent = (d.ftValue || '') + ' FEP · ' + (d.ftShare || '') + ' of total';
        t.appendChild(body);

        if (d.ftHint) {
            const hint = document.createElement('div');
            hint.className = 'fep-tt-hint';
            hint.textContent = d.ftHint;
            t.appendChild(hint);
        }

        t.classList.add('fep-tt-show');

        const r = el.getBoundingClientRect();
        const tw = t.offsetWidth;
        const th = t.offsetHeight;
        let x = r.left + r.width / 2 - tw / 2;
        x = Math.max(8, Math.min(x, window.innerWidth - tw - 8));
        let y = r.top - th - 9;
        if (y < 8) {
            y = r.bottom + 9;
        }
        t.style.left = x + 'px';
        t.style.top = y + 'px';
    });

    document.addEventListener('mouseout', function (e) {
        if (!e.relatedTarget || (activeEl && !activeEl.isConnected)) {
            hide();
        }
    });

    // Hide on click/tap/keypress/blur/scroll so Blazor DOM updates after clicking a pill
    // never leave a floating tooltip stuck on screen.
    document.addEventListener('pointerdown', hide, true);
    document.addEventListener('click', hide, true);
    document.addEventListener('keydown', hide, true);
    window.addEventListener('blur', hide);
    document.addEventListener('scroll', hide, true);
})();
