(function () {
    'use strict';

    function initReportFilter() {
        var forms = Array.from(document.querySelectorAll('[data-report-filter-form]'));
        forms.forEach(setupFilterForm);
    }

    function setupFilterForm(form) {
        var modeInput = form.querySelector('[data-report-mode-input]');
        var modeTabs = Array.from(form.querySelectorAll('[data-mode-tab]'));
        var modePanels = Array.from(form.querySelectorAll('[data-mode-panel]'));
        var quarterSelect = form.querySelector('select[name="quy"]');
        var quarterPills = Array.from(form.querySelectorAll('[data-quarter-pill]'));
        var primarySubmit = form.querySelector('button[type="submit"]:not([formaction])');

        function submitForm() {
            if (form.hasAttribute('data-apply-on-submit')) return;
            if (typeof form.requestSubmit === 'function') {
                form.requestSubmit(primarySubmit || undefined);
            } else {
                form.submit();
            }
        }

        function syncQuarterPills() {
            if (!quarterSelect || !quarterPills.length) return;
            var active = quarterSelect.value;
            quarterPills.forEach(function (pill) {
                var isMatch = pill.getAttribute('data-quarter-pill') === active;
                pill.classList.toggle('is-active', isMatch);
                pill.setAttribute('aria-pressed', String(isMatch));
            });
        }

        function applyMode(mode) {
            if (!mode) return;
            if (modeInput) modeInput.value = mode;

            modeTabs.forEach(function (tab) {
                var active = tab.getAttribute('data-mode-tab') === mode;
                tab.classList.toggle('is-active', active);
                tab.setAttribute('aria-selected', String(active));
            });

            modePanels.forEach(function (panel) {
                var active = panel.getAttribute('data-mode-panel') === mode;
                panel.hidden = !active;
                panel.querySelectorAll('input, select').forEach(function (el) {
                    el.disabled = !active;
                });
            });
        }

        modeTabs.forEach(function (tab) {
            tab.addEventListener('click', function () {
                var nextMode = tab.getAttribute('data-mode-tab');
                var prevMode = modeInput ? modeInput.value : '';
                var previousYear = form.querySelector('select[name="nam"]:enabled');
                applyMode(nextMode);
                var currentYear = form.querySelector('select[name="nam"]:enabled');
                if (previousYear && currentYear) currentYear.value = previousYear.value;
                if (nextMode !== 'tuy-chon' && nextMode !== prevMode) {
                    submitForm();
                }
            });
        });

        quarterPills.forEach(function (pill) {
            pill.addEventListener('click', function () {
                if (!quarterSelect) return;
                quarterSelect.value = pill.getAttribute('data-quarter-pill');
                syncQuarterPills();
                submitForm();
            });
        });

        form.querySelectorAll('select').forEach(function (select) {
            select.addEventListener('change', function () {
                if (select === quarterSelect) syncQuarterPills();
                submitForm();
            });
        });

        applyMode(modeInput ? modeInput.value : 'thang');
        syncQuarterPills();
    }

    function initReportChart() {
        var chart = document.querySelector('[data-report-chart]');
        if (!chart) return;

        var toggleButtons = Array.from(chart.querySelectorAll('[data-chart-metric]'));
        var cols = Array.from(chart.querySelectorAll('[data-bar-col]'));
        var legend = chart.querySelector('[data-chart-legend]');
        var tooltip = chart.querySelector('[data-chart-tooltip]');
        var maxGross = Math.max(1, Number(chart.getAttribute('data-max-gross')) || 0);
        var maxNet = Math.max(1, Number(chart.getAttribute('data-max-net')) || 0);

        function setMetric(metric) {
            toggleButtons.forEach(function (btn) {
                var active = btn.getAttribute('data-chart-metric') === metric;
                btn.classList.toggle('is-active', active);
                btn.setAttribute('aria-pressed', String(active));
            });

            var denom = metric === 'net' ? maxNet : maxGross;
            cols.forEach(function (col) {
                var bar = col.querySelector('[data-bar-fill]');
                var valueEl = col.querySelector('[data-bar-value]');
                if (!bar || !valueEl) return;

                var val = metric === 'net'
                    ? Math.max(0, Number(col.getAttribute('data-net-scaled')) || 0)
                    : Math.max(0, Number(col.getAttribute('data-gross-scaled')) || 0);
                var labelText = metric === 'net'
                    ? col.getAttribute('data-net-text')
                    : col.getAttribute('data-gross-text');

                var pct = denom > 0 ? Math.round((val / denom) * 100) : 0;
                bar.style.height = pct + '%';
                bar.classList.toggle('is-net', metric === 'net');
                valueEl.textContent = labelText || '0';
            });

            if (legend) {
                legend.textContent = metric === 'net'
                    ? legend.getAttribute('data-net-label')
                    : legend.getAttribute('data-gross-label');
                legend.classList.toggle('is-net', metric === 'net');
            }
        }

        function showTooltip(col) {
            if (!tooltip) return;
            tooltip.querySelector('[data-tt-period]').textContent = col.getAttribute('data-tt-period') || '';
            tooltip.querySelector('[data-tt-gross]').textContent = col.getAttribute('data-tt-gross') || '';
            tooltip.querySelector('[data-tt-refund]').textContent = col.getAttribute('data-tt-refund') || '';
            tooltip.querySelector('[data-tt-net]').textContent = col.getAttribute('data-tt-net') || '';
            tooltip.querySelector('[data-tt-tickets]').textContent = col.getAttribute('data-tt-tickets') || '';
            tooltip.hidden = false;
        }

        function hideTooltip() {
            if (tooltip) tooltip.hidden = true;
        }

        cols.forEach(function (col) {
            col.addEventListener('mouseenter', function () { showTooltip(col); });
            col.addEventListener('focusin', function () { showTooltip(col); });
            col.addEventListener('mouseleave', hideTooltip);
            col.addEventListener('focusout', hideTooltip);
        });

        toggleButtons.forEach(function (btn) {
            btn.addEventListener('click', function () {
                setMetric(btn.getAttribute('data-chart-metric'));
            });
        });
    }

    function initSalesTabs() {
        document.querySelectorAll('[data-sales-tabs]').forEach(function (container) {
            var tabs = Array.from(container.querySelectorAll('[data-sales-tab]'));
            var panels = Array.from(container.querySelectorAll('[data-sales-panel]'));
            if (!tabs.length || !panels.length) return;

            function activate(key) {
                tabs.forEach(function (tab) {
                    var active = tab.getAttribute('data-sales-tab') === key;
                    tab.classList.toggle('is-active', active);
                    tab.setAttribute('aria-selected', String(active));
                });
                panels.forEach(function (panel) {
                    panel.hidden = panel.getAttribute('data-sales-panel') !== key;
                });
            }

            tabs.forEach(function (tab) {
                tab.addEventListener('click', function () {
                    activate(tab.getAttribute('data-sales-tab'));
                });
            });
        });
    }

    function initExportPicker() {
        var picker = document.querySelector('[data-export-picker]');
        if (!picker) return;
        var boxes = Array.from(picker.querySelectorAll('[data-export-section]'));
        var countEl = picker.querySelector('[data-export-count]');
        var selectAll = picker.querySelector('[data-export-select-all]');
        var clearAll = picker.querySelector('[data-export-clear-all]');
        var english = document.documentElement.lang === 'en';

        function updateCount() {
            if (!countEl) return;
            var checked = boxes.filter(function (b) { return b.checked; }).length;
            countEl.textContent = checked + ' / ' + boxes.length + (english ? ' sections' : ' mục');
        }

        boxes.forEach(function (box) { box.addEventListener('change', updateCount); });
        if (selectAll) {
            selectAll.addEventListener('click', function () {
                boxes.forEach(function (b) { b.checked = true; });
                updateCount();
            });
        }
        if (clearAll) {
            clearAll.addEventListener('click', function () {
                boxes.forEach(function (b) { b.checked = false; });
                updateCount();
            });
        }
        updateCount();
    }

    function initCollapsibleReportCards() {
        var page = document.querySelector('.report-page');
        if (!page) return;
        var english = document.documentElement.lang === 'en';
        var cards = Array.from(page.querySelectorAll('.admin-card')).filter(function (card) {
            return !card.classList.contains('report-filter-card');
        });
        if (!cards.length) return;

        var storageKey = 'aeroviet.report.collapsed.v1';
        var saved = {};
        try { saved = JSON.parse(localStorage.getItem(storageKey) || '{}') || {}; } catch {}

        var controllers = [];

        cards.forEach(function (card, idx) {
            var body = card.querySelector(':scope > .admin-card__body');
            if (!body) return;
            var head = body.querySelector(':scope > .report-card-head, :scope > .admin-card__head');
            if (!head) {
                var headMain = body.querySelector(':scope > .admin-card__head-main');
                if (!headMain) return;
                head = document.createElement('div');
                head.className = 'report-card-head';
                body.insertBefore(head, headMain);
                head.appendChild(headMain);
            }

            var titleEl = head.querySelector('.av-card__title');
            var key = card.id || ('section-' + idx + '-' + ((titleEl && titleEl.textContent || '').trim().slice(0, 24)));

            var btn = document.createElement('button');
            btn.type = 'button';
            btn.className = 'report-collapse-btn';
            btn.innerHTML = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m6 9 6 6 6-6"/></svg>';

            var existingTools = Array.from(head.children).filter(function (child) {
                return !child.classList.contains('admin-card__head-main');
            });
            if (existingTools.length > 0) {
                var toolsWrap = document.createElement('div');
                toolsWrap.className = 'report-card-head__tools';
                existingTools.forEach(function (el) { toolsWrap.appendChild(el); });
                toolsWrap.appendChild(btn);
                head.appendChild(toolsWrap);
            } else {
                head.appendChild(btn);
            }

            function applyState(collapsed) {
                card.classList.toggle('is-collapsed', collapsed);
                btn.setAttribute('aria-expanded', String(!collapsed));
                var label = collapsed
                    ? (english ? 'Expand section' : 'Mở rộng khung báo cáo')
                    : (english ? 'Collapse section' : 'Thu gọn khung báo cáo');
                btn.title = label;
                btn.setAttribute('aria-label', label);
            }

            btn.addEventListener('click', function () {
                var next = !card.classList.contains('is-collapsed');
                applyState(next);
                saved[key] = next;
                try { localStorage.setItem(storageKey, JSON.stringify(saved)); } catch {}
                syncGlobalToggle();
            });

            applyState(Boolean(saved[key]));
            controllers.push({ key: key, card: card, applyState: applyState });
        });

        var toggleAllBtn = page.querySelector('[data-report-toggle-all]');
        function syncGlobalToggle() {
            if (!toggleAllBtn || !controllers.length) return;
            var allCollapsed = controllers.every(function (c) { return c.card.classList.contains('is-collapsed'); });
            var labelSpan = toggleAllBtn.querySelector('span');
            if (labelSpan) {
                labelSpan.textContent = allCollapsed
                    ? (english ? 'Expand all' : 'Mở rộng tất cả')
                    : (english ? 'Collapse all' : 'Thu gọn tất cả');
            }
            toggleAllBtn.setAttribute('aria-pressed', String(allCollapsed));
        }

        if (toggleAllBtn) {
            toggleAllBtn.addEventListener('click', function () {
                var allCollapsed = controllers.every(function (c) { return c.card.classList.contains('is-collapsed'); });
                var next = !allCollapsed;
                controllers.forEach(function (c) {
                    c.applyState(next);
                    saved[c.key] = next;
                });
                try { localStorage.setItem(storageKey, JSON.stringify(saved)); } catch {}
                syncGlobalToggle();
            });
            syncGlobalToggle();
        }
    }

    function initQuarterlyMatrix() {
        var section = document.getElementById('report-quarterly-matrix');
        if (!section) return;

        var form = section.querySelector('[data-qmatrix-form]');
        if (form) {
            form.querySelectorAll('select').forEach(function (select) {
                select.addEventListener('change', function () {
                    form.submit();
                });
            });
        }

        var chart = section.querySelector('[data-qmatrix-chart]');
        var tooltip = section.querySelector('[data-qmatrix-tooltip]');
        var bars = Array.from(section.querySelectorAll('[data-qmatrix-bar]'));
        var rows = Array.from(section.querySelectorAll('[data-qmatrix-row]'));
        var legendItems = Array.from(section.querySelectorAll('[data-qmatrix-legend-item]'));
        var activeSeries = null;

        function showTooltip(bar) {
            if (!tooltip) return;
            tooltip.querySelector('[data-qt-name]').textContent = bar.getAttribute('data-qt-name') || '';
            tooltip.querySelector('[data-qt-period]').textContent = bar.getAttribute('data-qt-period') || '';
            tooltip.querySelector('[data-qt-gross]').textContent = bar.getAttribute('data-qt-gross') || '';
            tooltip.querySelector('[data-qt-net]').textContent = bar.getAttribute('data-qt-net') || '';
            tooltip.querySelector('[data-qt-tickets]').textContent = bar.getAttribute('data-qt-tickets') || '';
            tooltip.hidden = false;
        }

        function hideTooltip() {
            if (tooltip) tooltip.hidden = true;
        }

        function applyHighlight(series) {
            activeSeries = activeSeries === series ? null : series;
            var hasActive = Boolean(activeSeries);

            bars.forEach(function (bar) {
                var isMatch = hasActive && bar.getAttribute('data-series') === activeSeries;
                bar.classList.toggle('is-highlighted', isMatch);
                bar.classList.toggle('is-dimmed', hasActive && !isMatch);
            });
            rows.forEach(function (row) {
                var isMatch = hasActive && row.getAttribute('data-qmatrix-row') === activeSeries;
                row.classList.toggle('is-highlighted', isMatch);
            });
            legendItems.forEach(function (btn) {
                var isMatch = hasActive && btn.getAttribute('data-qmatrix-legend-item') === activeSeries;
                btn.classList.toggle('is-highlighted', isMatch);
                btn.classList.toggle('is-dimmed', hasActive && !isMatch);
            });
        }

        bars.forEach(function (bar) {
            bar.addEventListener('mouseenter', function () { showTooltip(bar); });
            bar.addEventListener('focus', function () { showTooltip(bar); });
            bar.addEventListener('mouseleave', hideTooltip);
            bar.addEventListener('blur', hideTooltip);
            bar.addEventListener('click', function () {
                applyHighlight(bar.getAttribute('data-series'));
            });
        });

        rows.forEach(function (row) {
            row.addEventListener('click', function () {
                applyHighlight(row.getAttribute('data-qmatrix-row'));
            });
            row.addEventListener('keydown', function (ev) {
                if (ev.key === 'Enter' || ev.key === ' ') {
                    ev.preventDefault();
                    applyHighlight(row.getAttribute('data-qmatrix-row'));
                }
            });
        });

        legendItems.forEach(function (btn) {
            btn.addEventListener('click', function () {
                applyHighlight(btn.getAttribute('data-qmatrix-legend-item'));
            });
        });

        if (chart) {
            chart.addEventListener('mouseleave', hideTooltip);
        }
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', function () {
            initReportFilter();
            initReportChart();
            initQuarterlyMatrix();
            initSalesTabs();
            initExportPicker();
            initCollapsibleReportCards();
        });
    } else {
        initReportFilter();
        initReportChart();
        initQuarterlyMatrix();
        initSalesTabs();
        initExportPicker();
        initCollapsibleReportCards();
    }
})();
