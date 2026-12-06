// Keep the originating account in view across server-rendered dialogs.
(() => {
    const list = document.querySelector('[data-account-list]');
    if (!list) return;
    const key = 'account-actions:' + list.dataset.accountList;
    try {
        const saved = JSON.parse(sessionStorage.getItem(key) || 'null');
        const dialog = document.querySelector('.av-modal[aria-modal="true"]');
        if (saved) {
            const trigger = Array.from(list.querySelectorAll('.account-row-actions a'))
                .find(link => link.href === saved.href);
            if (trigger) {
                window.scrollTo({ top: saved.top, behavior: 'instant' });
                if (!dialog) trigger.focus({ preventScroll: true });
            }
            if (!dialog) sessionStorage.removeItem(key);
        }
        list.addEventListener('click', event => {
            const link = event.target.closest('.account-row-actions a');
            if (link && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey)
                sessionStorage.setItem(key, JSON.stringify({ href: link.href, top: window.scrollY }));
        });
    } catch {
        // Dialog links also work when the browser disables session storage.
    }
})();
