// Global ArrowLeft/ArrowRight shortcut: advances a paged MudTable to the next/previous
// page, or (on the Tasks page's Weekly/Project week views) steps to the next/previous
// week. On the CRM board it scrolls one stage column; on the Tyme calendar it steps the
// previous/next period. Pure DOM click-through — no .NET interop needed, so it works on every page that
// has one of these controls without each page having to wire it up itself.
(function () {
    function isTypingIntoField(target) {
        if (!target) return false;
        var tag = target.tagName;
        if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return true;
        if (target.isContentEditable) return true;
        return false;
    }

    function isInsideExcludedRegion(target) {
        if (!target || !target.closest) return false;
        // Dialogs, date-picker calendars, and open dropdowns/menus already use arrow
        // keys for their own navigation (day-to-day, month-to-month, option-to-option) —
        // don't hijack those.
        // The Tyme calendar (.task-calendar) is the one calendar these keys steer, so it is not excluded.
        return !!target.closest('.mud-dialog, .mud-picker-content, .mud-popover, .mud-menu')
            || (!!target.closest('.mud-calendar') && !target.closest('.task-calendar'));
    }

    function firstEnabledVisible(selector) {
        var els = document.querySelectorAll(selector);
        for (var i = 0; i < els.length; i++) {
            var el = els[i];
            if (!el.disabled && el.offsetParent !== null) return el;
        }
        return null;
    }

    // MudCalendar's toolbar chevrons have no aria-label, so find them by the Material
    // chevron icon path they render. Scoped to .task-calendar (Tyme calendar page).
    var CHEVRON_LEFT = 'M15.41 7.41';
    var CHEVRON_RIGHT = 'M10 6L8.59 7.41';

    function calendarNavButton(forward) {
        var cal = document.querySelector('.task-calendar');
        if (!cal) return null;
        var prefix = forward ? CHEVRON_RIGHT : CHEVRON_LEFT;
        var buttons = cal.querySelectorAll('button');
        for (var i = 0; i < buttons.length; i++) {
            var path = buttons[i].querySelector('svg path');
            var d = path && path.getAttribute('d');
            if (d && d.indexOf(prefix) === 0 && !buttons[i].disabled && buttons[i].offsetParent !== null)
                return buttons[i];
        }
        return null;
    }

    // CRM board: jump the board sideways by one stage column.
    function scrollBoardByColumn(forward) {
        var board = document.querySelector('.crm-board');
        if (!board || board.offsetParent === null || board.scrollWidth <= board.clientWidth) return false;
        var column = board.querySelector('.mud-paper');
        var gap = parseFloat(getComputedStyle(board).columnGap) || 12;
        var step = column ? column.getBoundingClientRect().width + gap : 280;
        board.scrollBy({ left: forward ? step : -step, behavior: 'smooth' });
        return true;
    }

    // CRM board: size the board to the space left under its own top edge so the page
    // itself never needs a vertical scrollbar. A fixed vh offset breaks whenever the
    // filter bar wraps, the banner shows, or the window is resized.
    var BOARD_BOTTOM_SPACE = 24;
    var fitQueued = false;

    // Live collection: checking its length on each mutation is far cheaper than a selector query.
    var boards = document.getElementsByClassName('crm-board');

    function fitBoardHeight() {
        fitQueued = false;
        var board = boards[0];
        if (!board || board.offsetParent === null) return;
        var top = board.getBoundingClientRect().top;
        var room = window.innerHeight - top - BOARD_BOTTOM_SPACE;
        board.style.maxHeight = Math.max(room, 320) + 'px';
    }

    function queueFit() {
        // Most pages have no board: skip the frame and layout work for them.
        if (fitQueued || boards.length === 0) return;
        fitQueued = true;
        window.requestAnimationFrame(fitBoardHeight);
    }

    window.addEventListener('resize', queueFit);
    new MutationObserver(queueFit).observe(document.body, { childList: true, subtree: true });

    function handleKeydown(e) {
        if ((e.ctrlKey || e.metaKey) && !e.altKey && document.querySelector('[data-expense-editor]')) {
            if (e.key === 's' || e.key === 'S') {
                var save = firstEnabledVisible('[data-expense-save]');
                if (save) {
                    e.preventDefault();
                    save.click();
                }
                return;
            }
            if (e.key === 'n' || e.key === 'N') {
                var add = firstEnabledVisible('[data-expense-add-line]');
                if (add) {
                    e.preventDefault();
                    add.click();
                }
                return;
            }
        }

        if (e.ctrlKey || e.metaKey || e.altKey || e.shiftKey) return;
        if (e.key !== 'ArrowRight' && e.key !== 'ArrowLeft') return;
        if (isTypingIntoField(e.target) || isInsideExcludedRegion(e.target)) return;

        var forward = e.key === 'ArrowRight';

        if (scrollBoardByColumn(forward)) {
            e.preventDefault();
            return;
        }

        var calBtn = calendarNavButton(forward);
        if (calBtn) {
            e.preventDefault();
            calBtn.click();
            return;
        }

        // Week navigation (Tasks page) takes priority over a table pager on the off
        // chance both are ever present on the same page — it's the more specific control.
        var weekBtn = firstEnabledVisible(forward
            ? 'button[aria-label="Next week"]'
            : 'button[aria-label="Previous week"]');
        if (weekBtn) {
            e.preventDefault();
            weekBtn.click();
            return;
        }

        var pagerBtn = firstEnabledVisible(forward
            ? '.mud-table-pagination-next-button'
            : '.mud-table-pagination-before-button');
        if (pagerBtn) {
            e.preventDefault();
            pagerBtn.click();
        }
    }

    document.addEventListener('keydown', handleKeydown);
})();
