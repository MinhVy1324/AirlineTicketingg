// AeroViet · tương tác phía khách hàng: danh sách chuyến bay, chọn ghế, thanh toán.

(function () {
    'use strict';

    document.addEventListener('click', function (event) {
        var opener = event.target.closest('[data-open-dialog]');
        if (opener) {
            var dialog = document.getElementById(opener.dataset.openDialog);
            if (dialog && !dialog.open) dialog.showModal();
        }
        var closer = event.target.closest('[data-close-dialog]');
        if (closer) closer.closest('dialog')?.close();
    });

    var english = document.documentElement.lang === 'en';
    function initQuickLookup() {
        const lookups = Array.from(document.querySelectorAll('[data-lookup-target]'));
        if (!lookups.length) return;

        const normalize = value => (value || '').toLocaleLowerCase().normalize('NFD')
            .replace(/[\u0300-\u036f]/g, '').replace(/đ/g, 'd').replace(/\s+/g, ' ').trim();

        lookups.forEach(function (lookup) {
            const search = lookup.querySelector('.quick-query');
            const summary = lookup.querySelector('summary');
            const choices = Array.from(lookup.querySelectorAll('[data-choice]'));
            const empty = lookup.querySelector('.quick-empty');
            if (!search || !summary) return;

            let activeIndex = -1;
            const visibleChoices = () => choices.filter(b => !b.hidden);

            function setActive(nextIndex) {
                const visible = visibleChoices();
                choices.forEach(b => b.classList.remove('is-focused'));
                if (!visible.length || nextIndex < 0) {
                    activeIndex = -1;
                    return;
                }
                activeIndex = Math.max(0, Math.min(nextIndex, visible.length - 1));
                const current = visible[activeIndex];
                current.classList.add('is-focused');
                current.scrollIntoView({ block: 'nearest' });
            }

            function filter() {
                const words = normalize(search.value).split(' ').filter(Boolean);
                choices.forEach(b => {
                    const text = normalize(b.textContent + ' ' + (b.dataset.choice || ''));
                    b.hidden = words.length > 0 && !words.every(w => text.includes(w));
                });
                if (empty) empty.hidden = visibleChoices().length > 0;
                setActive(-1);
            }

            function selectChoice(button) {
                lookup.open = false;
                const target = document.getElementById(lookup.dataset.lookupTarget);
                if (target) {
                    target.value = button.dataset.choice || '';
                    target.dispatchEvent(new Event('input', { bubbles: true }));
                    target.dispatchEvent(new Event('change', { bubbles: true }));
                    target.focus();
                    const form = target.form;
                    if (form && (form.method || 'get').toLowerCase() === 'get') {
                        if (typeof form.requestSubmit === 'function') form.requestSubmit();
                        else form.submit();
                    }
                } else if (lookup.dataset.lookupTarget === 'flight-selection' && button.dataset.choice) {
                    window.location.assign(button.dataset.choice);
                }
            }

            lookup.addEventListener('toggle', () => {
                if (lookup.open) {
                    lookups.forEach(other => { if (other !== lookup) other.open = false; });
                    filter();
                    search.focus();
                } else {
                    setActive(-1);
                }
            });
            search.addEventListener('input', filter);
            search.addEventListener('keydown', e => {
                const visible = visibleChoices();
                if (e.key === 'ArrowDown') {
                    e.preventDefault();
                    setActive(activeIndex + 1);
                } else if (e.key === 'ArrowUp') {
                    e.preventDefault();
                    setActive(activeIndex <= 0 ? visible.length - 1 : activeIndex - 1);
                } else if (e.key === 'Enter') {
                    e.preventDefault();
                    const picked = (activeIndex >= 0 ? visible[activeIndex] : null) || visible[0];
                    if (picked) selectChoice(picked);
                }
            });
            lookup.addEventListener('keydown', e => {
                if (e.key === 'Escape') {
                    lookup.open = false;
                    summary.focus();
                }
            });
            choices.forEach(b => b.addEventListener('click', () => selectChoice(b)));
        });

        document.addEventListener('click', event => {
            lookups.forEach(lookup => {
                if (lookup.open && !lookup.contains(event.target)) {
                    lookup.open = false;
                }
            });
        });
    }
    var t = function (vietnamese, translation) { return english ? translation : vietnamese; };
    var money = function (value) {
        var amount = Number(value) || 0;
        return amount.toLocaleString('vi-VN', { maximumFractionDigits: 0 }) + ' ₫';
    };

    // ------------------------------------------------ danh sách chuyến bay

    function initFlightList() {
        var button = document.querySelector('[data-show-more]');
        if (!button) {
            return;
        }

        var items = Array.prototype.slice.call(document.querySelectorAll('[data-flight-item]'));
        var label = button.querySelector('[data-show-more-label]');
        var step = Math.max(1, parseInt(button.getAttribute('data-step'), 10) || 3);
        items.forEach(function (item, index) { item.classList.toggle('is-hidden', index >= step); });
        var moreWrapper = button.closest('.results-more');
        if (moreWrapper) moreWrapper.hidden = false;

        var update = function () {
            var hidden = items.filter(function (item) {
                return item.classList.contains('is-hidden');
            });
            if (!hidden.length) {
                var wrapper = button.closest('.results-more');
                if (wrapper) {
                    wrapper.classList.add('is-hidden');
                } else {
                    button.hidden = true;
                }
                return;
            }
            if (label) {
                var count = Math.min(step, hidden.length);
                label.textContent = t('Xem thêm ' + count + ' chuyến',
                    'Show ' + count + ' more ' + (count === 1 ? 'flight' : 'flights'));
            }
        };

        button.addEventListener('click', function () {
            var hidden = items.filter(function (item) {
                return item.classList.contains('is-hidden');
            });
            hidden.slice(0, step).forEach(function (item) {
                item.classList.remove('is-hidden');
            });
            update();
            var firstNewLink = hidden[0] && hidden[0].querySelector('a[href]');
            if (firstNewLink) firstNewLink.focus();
        });

        update();
    }

    // ------------------------------------------------------- chọn chỗ ngồi

    function initSeatPicker() {
        var pickers = Array.from(document.querySelectorAll('[data-seat-area]')).map(initSeatArea).filter(Boolean);
        new Set(pickers.map(function (picker) { return picker.form; })).forEach(function (form) {
            form.addEventListener('submit', function (event) {
                var missing = pickers.find(function (picker) { return picker.form === form && picker.missing() !== -1; });
                if (missing) {
                    event.preventDefault();
                    missing.focusMissing();
                }
            });
        });
    }

    function initSeatArea(area) {
        var form = area.closest('form');
        var grid = area.querySelector('[data-seat-grid]');
        var persons = Array.from(area.querySelectorAll('[data-seat-passenger]')).map(function (person) {
            return {
                input: person.querySelector('[data-seat-input]'),
                button: person.querySelector('[data-seat-person]'),
                status: person.querySelector('[data-seat-choice]'),
                fallback: person.querySelector('[data-seat-fallback]')
            };
        });
        var isJourney = persons.length > 0;
        var fields = isJourney ? persons : [{ input: form && form.querySelector('[data-seat-input]') }];
        if (!form || !grid || fields.some(function (field) { return !field.input; })) return null;

        var buttons = Array.from(grid.querySelectorAll('button[data-seat-code]'));
        var taken = new Set(buttons.filter(function (button) { return button.disabled; }));
        var codes = new Set(buttons.filter(function (button) { return !button.disabled; }).map(seatCode));
        var submit = !isJourney && form.querySelector('[data-seat-submit]');
        var title = area.querySelector('[data-seat-title]');
        var badge = area.querySelector('[data-seat-badge]');
        var price = area.querySelector('[data-seat-price]');
        var hint = area.querySelector('[data-seat-hint]');
        var activePerson = area.querySelector('[data-seat-active-person]');
        var seen = new Set();
        var active = 0;

        function seatCode(button) { return button.dataset.seatCode; }
        function missing() { return fields.findIndex(function (field) { return !field.input.value; }); }
        function available() { return buttons.filter(function (button) { return !button.disabled; }); }
        function tabStop(button, focus) {
            buttons.forEach(function (item) { item.tabIndex = item === button ? 0 : -1; });
            if (focus && button) button.focus();
        }

        fields.forEach(function (field, index) {
            var code = field.input.value;
            if (seen.has(code) || !codes.has(code)) field.input.value = '';
            else seen.add(code);
            if (!isJourney) return;
            field.input.required = false;
            field.fallback.hidden = true;
            field.button.hidden = false;
            field.button.addEventListener('click', function () {
                active = index;
                render();
            });
        });

        if (isJourney) {
            area.querySelector('[data-seat-panel]').hidden = false;
            active = Math.max(0, missing());
        }

        function render() {
            var code = fields[active].input.value;
            var otherChoices = new Set(fields.filter(function (field, index) { return index !== active; })
                .map(function (field) { return field.input.value; }));
            var selected = null;
            buttons.forEach(function (button) {
                var assigned = otherChoices.has(seatCode(button));
                var blocked = taken.has(button) || assigned;
                var current = !blocked && seatCode(button) === code;
                button.disabled = blocked;
                button.classList.toggle('is-taken', blocked);
                button.classList.toggle('is-selected', current);
                button.setAttribute('aria-pressed', String(current));
                button.textContent = current ? '✓' : blocked ? '×' : button.dataset.seatLetter;
                if (current) selected = button;
            });

            persons.forEach(function (person, index) {
                var chosen = person.input.value;
                person.button.setAttribute('aria-pressed', String(index === active));
                person.status.textContent = chosen ? t('Ghế ', 'Seat ') + chosen : t('Chưa chọn ghế', 'No seat selected');
            });
            if (activePerson) activePerson.textContent = fields[active].button.dataset.seatPersonName;

            if (title) title.textContent = selected ? t('Ghế ', 'Seat ') + code + ' · ' + selected.dataset.seatTypeName : t('Chưa chọn chỗ ngồi', 'No seat selected');
            if (badge) badge.textContent = selected ? t('Đã chọn · ', 'Selected · ') + selected.dataset.seatPosition : t('Vui lòng chọn ghế', 'Choose a seat');
            var surcharge = selected ? Number(selected.dataset.seatSurcharge) || 0 : 0;
            if (price) price.textContent = selected ? (surcharge > 0 ? '+' + money(surcharge) : t('Miễn phí', 'Free')) : '';
            if (hint) hint.textContent = code
                ? t('Ghế sẽ được giữ khi bạn xác nhận thông tin và tiếp tục thanh toán.', 'Your seat will be held when you confirm your details and proceed to payment.')
                : t('Chọn một ghế còn trống để tiếp tục.', 'Choose an available seat to continue.');
            if (submit) submit.disabled = !code;
            tabStop(selected || available()[0], false);
        }

        buttons.forEach(function (button) {
            button.addEventListener('click', function () {
                if (button.disabled) return;
                fields[active].input.value = seatCode(button);
                render();
                if (!isJourney) {
                    var alert = area.parentElement.querySelector('.av-alert--danger');
                    if (alert) alert.hidden = true;
                }
            });
        });

        grid.addEventListener('keydown', function (event) {
            var seats = available();
            var index = seats.indexOf(event.target);
            if (index < 0) return;
            var key = event.key;
            var next;
            if (key === 'ArrowLeft') next = seats[index - 1];
            else if (key === 'ArrowRight') next = seats[index + 1];
            else if (key === 'Home') next = seats[0];
            else if (key === 'End') next = seats[seats.length - 1];
            else if (key === 'ArrowUp' || key === 'ArrowDown') {
                var code = seatCode(seats[index]);
                var row = Number(code.slice(0, -1));
                var step = key === 'ArrowUp' ? -1 : 1;
                var lastRow = Number(seatCode(seats[seats.length - 1]).slice(0, -1));
                for (var target = row + step; target >= 1 && target <= lastRow; target += step) {
                    next = seats.find(function (seat) { return seatCode(seat) === target + code.slice(-1); });
                    if (next) break;
                }
            } else return;
            event.preventDefault();
            tabStop(next, true);
        });

        render();
        return {
            form: form,
            missing: missing,
            focusMissing: function () {
                active = missing();
                if (active < 0) return;
                render();
                if (hint) {
                    hint.textContent = t('Vui lòng chọn ghế trước khi tiếp tục thanh toán.', 'Choose a seat before proceeding to payment.');
                }
                area.scrollIntoView({ block: 'start' });
                var firstSeat = available()[0];
                if (firstSeat) tabStop(firstSeat, true);
                else if (fields[active].button) fields[active].button.focus();
            }
        };
    }

    // ---------------------------------------------------- phương thức thanh toán

    var accountEditor = document.querySelector('[data-account-editor]');
    if (accountEditor) {
        var roleInput = accountEditor.querySelector('[name="vaiTro"]');
        var permissions = accountEditor.querySelector('[data-manager-permissions]');
        var updatePermissions = function () {
            permissions.disabled = roleInput.value !== 'Manager';
            permissions.style.display = permissions.disabled ? 'none' : '';
        };
        roleInput.addEventListener('change', updatePermissions);
        updatePermissions();
    }

    function initPayment() {
        var inputs = Array.prototype.slice.call(document.querySelectorAll('[data-payment-input]'));
        if (!inputs.length) {
            return;
        }

        var card = document.querySelector('[data-card-fields]');
        var transfer = document.querySelector('[data-transfer-fields]');
        var label = document.querySelector('[data-payment-submit]');
        var demoCardSelect = document.querySelector('[data-demo-card-select]');
        var customCardFields = document.querySelector('[data-custom-card-fields]');
        var cardNumberInput = document.querySelector('[data-card-number-input]');

        var syncCustomCard = function (paymentValue) {
            if (!customCardFields || !demoCardSelect) return;
            var showCustom = paymentValue === 'card' && demoCardSelect.value === 'custom';
            customCardFields.classList.toggle('is-hidden', !showCustom);
            customCardFields.querySelectorAll('input').forEach(function (el) {
                el.disabled = !showCustom;
            });
        };

        var apply = function (value) {
            if (card) {
                card.classList.toggle('is-hidden', value !== 'card');
            }
            if (transfer) {
                transfer.classList.toggle('is-hidden', value !== 'transfer');
            }
            if (label) {
                label.textContent = label.dataset[value + 'Label'];
            }
            syncCustomCard(value);
        };

        if (demoCardSelect) {
            demoCardSelect.addEventListener('change', function () {
                var current = inputs.find(function (input) { return input.checked; }) || inputs[0];
                syncCustomCard(current.value);
            });
        }

        if (cardNumberInput) {
            cardNumberInput.addEventListener('input', function () {
                var digits = cardNumberInput.value.replace(/\D/g, '').slice(0, 19);
                cardNumberInput.value = digits.replace(/(\d{4})(?=\d)/g, '$1 ');
            });
        }

        inputs.forEach(function (input) {
            input.addEventListener('change', function () {
                if (input.checked) {
                    apply(input.value);
                }
            });
        });

        var checked = inputs.find(function (input) { return input.checked; }) || inputs[0];
        apply(checked.value);
    }

    // ------------------------------------------------------- sắp xếp chuyến bay

    function initSort() {
        var select = document.querySelector('[data-sort-select]');
        if (!select) {
            return;
        }

        var form = select.form || select.closest('form');
        if (!form) {
            return;
        }

        select.addEventListener('change', function () {
            if (typeof form.requestSubmit === 'function') {
                form.requestSubmit();
            } else {
                form.submit();
            }
        });
    }

    function initAirportPicker(picker) {
        const input = picker.querySelector('input');
        const control = picker.querySelector('[data-airport-control]');
        const popup = picker.querySelector('.airport-picker__popup');
        const list = popup.querySelector('[role="listbox"]');
        const empty = popup.querySelector('[role="status"]');
        const options = Array.from(list.querySelectorAll('[data-airport-value]'));
        const normalize = value => value.toLowerCase().normalize('NFD')
            .replace(/[\u0300-\u036f]/g, '').replace(/đ/g, 'd').replace(/[().-]/g, ' ').replace(/\s+/g, ' ').trim();
        const searchText = options.map(option => normalize(option.textContent));
        let visible = [];
        let active = -1;

        input.setAttribute('role', 'combobox');
        input.setAttribute('aria-autocomplete', 'list');
        input.setAttribute('aria-controls', list.id);
        input.setAttribute('aria-expanded', 'false');

        function highlight(index) {
            const previous = visible[active];
            if (previous) previous.setAttribute('aria-selected', 'false');
            active = index;
            const option = visible[active];
            if (option) {
                option.setAttribute('aria-selected', 'true');
                input.setAttribute('aria-activedescendant', option.id);
                option.scrollIntoView({ block: 'nearest' });
            } else input.removeAttribute('aria-activedescendant');
        }

        function open(filter) {
            highlight(-1);
            const words = filter ? normalize(input.value).split(' ').filter(Boolean) : [];
            visible = options.filter((option, index) => {
                option.hidden = !words.every(word => searchText[index].includes(word));
                return !option.hidden;
            });
            empty.hidden = visible.length !== 0;
            popup.hidden = false;
            input.setAttribute('aria-expanded', 'true');
            list.scrollTop = 0;
        }

        function close() {
            highlight(-1);
            popup.hidden = true;
            input.setAttribute('aria-expanded', 'false');
        }

        function select(option) {
            input.value = option.dataset.airportValue;
            input.dispatchEvent(new Event('change', { bubbles: true }));
            close();
        }

        control.addEventListener('click', () => {
            input.focus();
            if (popup.hidden) open(false);
        });
        input.addEventListener('focus', () => open(false));
        input.addEventListener('input', () => open(true));
        input.addEventListener('blur', close);
        list.addEventListener('mousedown', event => event.preventDefault());
        list.addEventListener('click', event => {
            const option = event.target.closest('[data-airport-value]');
            if (option) select(option);
        });
        input.addEventListener('keydown', event => {
            if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                event.preventDefault();
                if (popup.hidden) open(false);
                if (visible.length) {
                    const next = event.key === 'ArrowDown' ? Math.min(active + 1, visible.length - 1)
                        : active < 0 ? visible.length - 1 : Math.max(0, active - 1);
                    highlight(next);
                }
            } else if (!popup.hidden && event.key === 'Escape') {
                event.preventDefault();
                close();
            } else if (!popup.hidden && event.key === 'Enter' && active >= 0) {
                event.preventDefault();
                select(visible[active]);
            }
        });
    }

    function init() {
        document.querySelectorAll('input[data-booking-name]').forEach(function (input) {
            // Keep the original value during composition for Vietnamese keyboards.
            input.addEventListener('change', function () { input.value = input.value.toUpperCase(); });
        });
        document.querySelectorAll('[data-airport-picker]').forEach(initAirportPicker);
        initGlobalDatePickers();
        var journeySearch = document.querySelector('[data-journey-search]');
        if (journeySearch) {
            var returnDate = journeySearch.querySelector('[data-return-date]');
            var departureDate = journeySearch.querySelector('[name="depart"]');
            var updateJourneySearch = function () {
                var roundtrip = journeySearch.querySelector('[name="trip"]:checked').value === 'roundtrip';
                returnDate.disabled = !roundtrip;
                returnDate.required = roundtrip;
                returnDate.min = departureDate.value;
                journeySearch.querySelectorAll('[name="trip"]').forEach(function (input) {
                    input.closest('label').classList.toggle('is-active', input.checked);
                });
            };
            journeySearch.addEventListener('change', updateJourneySearch);
            updateJourneySearch();
        }
        initQuickLookup();
        var promoEditor = document.querySelector('[data-promotion-editor]');
        if (promoEditor) {
            var promoType = promoEditor.querySelector('[data-promo-type]');
            var percentWrap = promoEditor.querySelector('[data-promo-percent-wrap]');
            var percentInput = promoEditor.querySelector('[data-promo-percent-input]');
            var percentChips = Array.from(promoEditor.querySelectorAll('[data-promo-percent-chip]'));
            var syncPromoPercent = function () {
                var show = promoType && promoType.value === 'percent';
                if (percentWrap) percentWrap.hidden = !show;
                if (percentInput) {
                    percentInput.disabled = !show;
                    percentInput.required = show;
                }
            };
            var syncChips = function () {
                if (!percentInput) return;
                percentChips.forEach(function (chip) {
                    chip.classList.toggle('is-active', chip.getAttribute('data-promo-percent-chip') === percentInput.value);
                });
            };
            if (promoType) promoType.addEventListener('change', syncPromoPercent);
            if (percentInput) percentInput.addEventListener('input', syncChips);
            percentChips.forEach(function (chip) {
                chip.addEventListener('click', function () {
                    if (!percentInput) return;
                    percentInput.value = chip.getAttribute('data-promo-percent-chip');
                    syncChips();
                    percentInput.focus();
                });
            });
            syncPromoPercent();
            syncChips();
        }
        document.querySelectorAll('[data-account-autofill]').forEach(function (button) {
            button.addEventListener('click', function () {
                var form = button.closest('form');
                if (!form) return;
                var mode = button.getAttribute('data-account-autofill');
                var setField = function (selector, value) {
                    if (!value) return;
                    var field = form.querySelector(selector);
                    if (!field) return;
                    field.value = value;
                    field.dispatchEvent(new Event('input', { bubbles: true }));
                    field.dispatchEvent(new Event('change', { bubbles: true }));
                };
                if (mode === 'journey') {
                    setField('input[name="People[0].Person.LastName"]', button.dataset.lastName);
                    setField('input[name="People[0].Person.FirstName"]', button.dataset.firstName);
                    setField('input[name="People[0].Person.DateOfBirth"]', button.dataset.dob);
                    setField('select[name="People[0].Person.Gender"]', button.dataset.gender);
                    setField('input[name="People[0].Person.Nationality"]', button.dataset.nationality);
                    setField('input[name="People[0].Person.IdentityNumber"]', button.dataset.idNumber);
                    setField('input[name="ContactName"]', button.dataset.contactName);
                    setField('input[name="Email"]', button.dataset.email);
                    setField('input[name="Phone"]', button.dataset.phone);
                } else {
                    setField('#lastName', button.dataset.lastName);
                    setField('#firstName', button.dataset.firstName);
                    setField('#dateOfBirth', button.dataset.dob);
                    setField('#gender', button.dataset.gender);
                    setField('#nationality', button.dataset.nationality);
                    setField('#identityNumber', button.dataset.idNumber);
                    setField('#email', button.dataset.email);
                    setField('#phone', button.dataset.phone);
                }
                var label = button.querySelector('span');
                if (label) {
                    var original = button.dataset.originalLabel || label.textContent;
                    button.dataset.originalLabel = original;
                    label.textContent = t('Đã điền thông tin tài khoản', 'Account details filled');
                    window.setTimeout(function () { label.textContent = original; }, 2200);
                }
            });
        });
        var aboutLink = document.querySelector('.av-nav__menu [data-nav-key="about"]');
        var helpLink = document.querySelector('.av-nav__menu [data-nav-key="help"]');
        if (aboutLink && helpLink && window.location.pathname.toLowerCase().startsWith('/gioi-thieu')) {
            var syncHelpNav = function () {
                var isHelp = window.location.hash.toLowerCase() === '#ho-tro';
                aboutLink.classList.toggle('is-active', !isHelp);
                helpLink.classList.toggle('is-active', isHelp);
            };
            window.addEventListener('hashchange', syncHelpNav);
            syncHelpNav();
        }
        initFlightList();
        initSeatPicker();
        initAircraftSeatEditors();
        initPayment();
        initSort();
        var filterDrawer = document.querySelector('[data-filter-drawer]');
        if (filterDrawer && window.matchMedia) {
            var compactFilters = window.matchMedia('(max-width: 1080px)');
            var adaptFilters = function () {
                filterDrawer.open = !compactFilters.matches || filterDrawer.getAttribute('data-filter-errors') === 'true';
            };
            adaptFilters();
            if (compactFilters.addEventListener) compactFilters.addEventListener('change', adaptFilters);
        }
        var summary = document.querySelector('[data-validation-summary]');
        if (summary) {
            summary.focus();
            summary.addEventListener('click', function (event) {
                var link = event.target.closest('a[href^="#"]');
                if (!link) return;
                var target = document.getElementById(link.hash.slice(1));
                if (!target) return;
                var control = target.matches('input, select, textarea, button') ? target
                    : target.querySelector('input:not([type="hidden"]), select, textarea, button:not(:disabled)');
                if (control) { event.preventDefault(); control.focus(); }
            });
        }
        initStaffNav();
        var deadline = document.querySelector('[data-hold-until]');
        if (deadline) {
            var expires = Date.parse(deadline.getAttribute('data-hold-until'));
            if (Number.isFinite(expires)) {
                var notice = deadline.closest('.av-alert');
                var status = document.querySelector('[data-hold-status]');
                var state = 'held';
                var updateHold = function () {
                    var seconds = Math.max(0, Math.ceil((expires - Date.now()) / 1000));
                    deadline.textContent = seconds > 0
                        ? t('Thời gian giữ chỗ còn ', 'Time left on your hold: ') + Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0')
                        : t('Đặt chỗ đã hết hạn. Vui lòng tìm chuyến và đặt lại.', 'Your booking hold has expired. Search for a flight and book again.');
                    var nextState = seconds === 0 ? 'expired' : seconds <= 120 ? 'urgent' : 'held';
                    if (nextState !== state) {
                        state = nextState;
                        if (notice) notice.dataset.holdState = state;
                        if (status) status.textContent = state === 'expired'
                            ? deadline.textContent : t('Thời gian giữ chỗ còn không quá hai phút.', 'Your booking hold expires in two minutes or less.');
                    }
                    if (!seconds) {
                        document.querySelectorAll('form[action="/dat-ve/thanh-toan"] button[type="submit"], form[action="/dat-ve/khuyen-mai"] button').forEach(function (button) { button.disabled = true; });
                        clearInterval(holdTimer);
                    }
                };
                var holdTimer = setInterval(updateHold, 1000);
                updateHold();
            }
        }
    }

    function initStaffNav() {
        var toggle = document.getElementById('admin-nav-toggle');
        var side = document.getElementById('staff-navigation');
        var open = document.querySelector('[data-staff-nav-open]');
        var close = document.querySelector('[data-staff-nav-close]');
        if (!toggle || !side || !open || !close) return;
        var small = window.matchMedia('(max-width: 1024px)');
        var rail = document.querySelector('[data-manager-rail]');
        if (rail) {
            var compact = false;
            try { compact = localStorage.getItem('aeroviet.manager.compactNav') === 'true'; } catch {}
            var updateRail = function () {
                document.body.classList.toggle('manager-nav-compact', compact && !small.matches);
                rail.hidden = small.matches;
                rail.setAttribute('aria-expanded', String(!compact));
                rail.title = compact ? t('Mở rộng thanh điều hướng', 'Expand sidebar') : t('Thu gọn thanh điều hướng', 'Collapse sidebar');
                rail.setAttribute('aria-label', rail.title);
            };
            rail.addEventListener('click', function () {
                compact = !compact;
                try { localStorage.setItem('aeroviet.manager.compactNav', String(compact)); } catch {}
                updateRail();
            });
            small.addEventListener('change', updateRail);
            updateRail();
        }
        var update = function () {
            var expanded = small.matches && toggle.checked;
            side.inert = small.matches && !expanded;
            open.setAttribute('aria-expanded', expanded ? 'true' : 'false');
        };
        open.addEventListener('click', function () {
            toggle.checked = !toggle.checked;
            update();
            if (toggle.checked) window.requestAnimationFrame(function () { if (toggle.checked) close.focus(); });
        });
        var collapse = function () {
            toggle.checked = false;
            update();
            open.focus();
        };
        close.addEventListener('click', collapse);
        toggle.addEventListener('change', function () {
            update();
            if (!toggle.checked) open.focus();
        });
        document.addEventListener('keydown', function (event) {
            if (event.key === 'Escape' && toggle.checked && small.matches) collapse();
        });
        small.addEventListener('change', function () {
            toggle.checked = false;
            update();
        });
        update();
    }

    function initAircraftSeatEditors() {
        var editors = document.querySelectorAll('[data-aircraft-seat-editor]');
        if (!editors.length) return;
        var letters = ['A', 'B', 'C', 'D', 'E', 'F'];

        editors.forEach(function (root) {
            var hiddenInput = root.querySelector('[data-business-input]');
            var grid = root.querySelector('[data-seat-editor-grid]');
            var businessBadge = root.querySelector('[data-business-count]');
            var economyBadge = root.querySelector('[data-economy-count]');
            var bulkFrom = root.querySelector('[data-bulk-from]');
            var bulkTo = root.querySelector('[data-bulk-to]');
            if (!hiddenInput || !grid) return;

            var form = root.closest('form');
            var countSelector = root.dataset.seatCountSelector || "input[name='SoGhe']";
            var seatCountInput = form ? form.querySelector(countSelector) : null;

            var totalSeats = parseInt(root.dataset.initialSeats || '180', 10) || 180;
            var selected = new Set(
                (hiddenInput.value || '')
                    .split(/[,\s;]+/)
                    .map(function (s) { return s.trim().toUpperCase(); })
                    .filter(Boolean)
            );

            function rowCountFor(n) {
                return n > 0 ? Math.ceil(n / 6) : 0;
            }

            function validSeatsFor(n) {
                var valid = [];
                var rows = rowCountFor(n);
                for (var r = 1; r <= rows; r++) {
                    for (var c = 0; c < 6; c++) {
                        if ((r - 1) * 6 + c >= n) break;
                        valid.push(r + letters[c]);
                    }
                }
                return valid;
            }

            function syncHiddenAndStats() {
                var validOrder = validSeatsFor(totalSeats);
                var validSet = new Set(validOrder);
                Array.from(selected).forEach(function (code) {
                    if (!validSet.has(code)) selected.delete(code);
                });
                var ordered = validOrder.filter(function (code) { return selected.has(code); });
                hiddenInput.value = ordered.join(',');

                var bCount = ordered.length;
                var eCount = Math.max(0, totalSeats - bCount);
                if (businessBadge) businessBadge.textContent = t('Thương gia: ' + bCount + ' ghế', 'Business: ' + bCount + ' seats');
                if (economyBadge) economyBadge.textContent = t('Phổ thông: ' + eCount + ' ghế', 'Economy: ' + eCount + ' seats');

                var maxRow = Math.max(1, rowCountFor(totalSeats));
                if (bulkFrom) {
                    bulkFrom.max = String(maxRow);
                    if (parseInt(bulkFrom.value || '1', 10) > maxRow) bulkFrom.value = '1';
                }
                if (bulkTo) {
                    bulkTo.max = String(maxRow);
                    if (parseInt(bulkTo.value || '5', 10) > maxRow) bulkTo.value = String(maxRow);
                }
            }

            function renderGrid() {
                syncHiddenAndStats();
                var rows = rowCountFor(totalSeats);
                var frag = document.createDocumentFragment();
                for (var r = 1; r <= rows; r++) {
                    var rowEl = document.createElement('div');
                    rowEl.className = 'aircraft-seat-editor__row';

                    var rowCodes = [];
                    for (var colIdx = 0; colIdx < 6; colIdx++) {
                        if ((r - 1) * 6 + colIdx < totalSeats) {
                            rowCodes.push(r + letters[colIdx]);
                        }
                    }
                    var allBusiness = rowCodes.length > 0 && rowCodes.every(function (code) { return selected.has(code); });

                    for (var c = 0; c < 6; c++) {
                        if (c === 3) {
                            var rowBtn = document.createElement('button');
                            rowBtn.type = 'button';
                            rowBtn.className = 'ase-row-btn' + (allBusiness ? ' is-row-business' : '');
                            rowBtn.textContent = String(r);
                            rowBtn.title = t('Bấm để chọn/bỏ cả hàng ' + r, 'Toggle entire row ' + r);
                            rowBtn.dataset.rowNumber = String(r);
                            rowEl.appendChild(rowBtn);
                        }
                        if ((r - 1) * 6 + c >= totalSeats) {
                            var spacer = document.createElement('span');
                            spacer.className = 'ase-seat--empty';
                            rowEl.appendChild(spacer);
                            continue;
                        }
                        var code = r + letters[c];
                        var isBiz = selected.has(code);
                        var btn = document.createElement('button');
                        btn.type = 'button';
                        btn.className = 'ase-seat' + (isBiz ? ' is-business' : '');
                        btn.dataset.seatCode = code;
                        btn.setAttribute('aria-pressed', isBiz ? 'true' : 'false');
                        btn.title = code + ' · ' + (isBiz ? t('Hạng Thương gia (Business · 200%)', 'Business Class (200%)') : t('Hạng Phổ thông (Economy)', 'Economy Class'));
                        btn.textContent = code;
                        rowEl.appendChild(btn);
                    }
                    frag.appendChild(rowEl);
                }
                grid.innerHTML = '';
                grid.appendChild(frag);
            }

            grid.addEventListener('click', function (event) {
                var seatBtn = event.target.closest('button[data-seat-code]');
                if (seatBtn) {
                    var code = seatBtn.dataset.seatCode;
                    if (selected.has(code)) selected.delete(code);
                    else selected.add(code);
                    renderGrid();
                    return;
                }
                var rowBtn = event.target.closest('button[data-row-number]');
                if (rowBtn) {
                    var r = parseInt(rowBtn.dataset.rowNumber, 10);
                    var rowCodes = [];
                    for (var c = 0; c < 6; c++) {
                        if ((r - 1) * 6 + c < totalSeats) rowCodes.push(r + letters[c]);
                    }
                    var allBiz = rowCodes.length > 0 && rowCodes.every(function (code) { return selected.has(code); });
                    rowCodes.forEach(function (code) {
                        if (allBiz) selected.delete(code);
                        else selected.add(code);
                    });
                    renderGrid();
                }
            });

            root.querySelectorAll('[data-bulk-apply]').forEach(function (btn) {
                btn.addEventListener('click', function () {
                    var mode = btn.dataset.bulkApply;
                    var maxRow = Math.max(1, rowCountFor(totalSeats));
                    var from = Math.max(1, Math.min(maxRow, parseInt(bulkFrom && bulkFrom.value || '1', 10) || 1));
                    var to = Math.max(from, Math.min(maxRow, parseInt(bulkTo && bulkTo.value || String(from), 10) || from));
                    if (bulkFrom) bulkFrom.value = String(from);
                    if (bulkTo) bulkTo.value = String(to);
                    for (var r = from; r <= to; r++) {
                        for (var c = 0; c < 6; c++) {
                            if ((r - 1) * 6 + c >= totalSeats) break;
                            var code = r + letters[c];
                            if (mode === 'business') selected.add(code);
                            else selected.delete(code);
                        }
                    }
                    renderGrid();
                });
            });

            root.querySelectorAll('[data-bulk-preset]').forEach(function (btn) {
                btn.addEventListener('click', function () {
                    var rowsCount = parseInt(btn.dataset.bulkPreset || '0', 10) || 0;
                    selected.clear();
                    var maxRow = Math.min(rowsCount, rowCountFor(totalSeats));
                    for (var r = 1; r <= maxRow; r++) {
                        for (var c = 0; c < 6; c++) {
                            if ((r - 1) * 6 + c >= totalSeats) break;
                            selected.add(r + letters[c]);
                        }
                    }
                    if (bulkFrom) bulkFrom.value = '1';
                    if (bulkTo) bulkTo.value = String(Math.max(1, maxRow));
                    renderGrid();
                });
            });

            if (seatCountInput) {
                var onCountChange = function () {
                    var parsed = parseInt((seatCountInput.value || '').replace(/\D/g, ''), 10);
                    if (!parsed || parsed < 1) return;
                    totalSeats = Math.min(parsed, 600);
                    renderGrid();
                };
                seatCountInput.addEventListener('input', onCountChange);
                seatCountInput.addEventListener('change', onCountChange);
            }

            renderGrid();
        });
    }

    function initGlobalDatePickers() {
        var inputs = Array.from(document.querySelectorAll('input[type="date"]'));
        if (!inputs.length) return;

        var activeInput = null;
        var popover = null;
        var viewYear = 2026;
        var viewMonth = 0;

        var monthLabels = english
            ? ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December']
            : ['Tháng 1', 'Tháng 2', 'Tháng 3', 'Tháng 4', 'Tháng 5', 'Tháng 6', 'Tháng 7', 'Tháng 8', 'Tháng 9', 'Tháng 10', 'Tháng 11', 'Tháng 12'];
        var weekdayLabels = english
            ? ['Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa', 'Su']
            : ['T2', 'T3', 'T4', 'T5', 'T6', 'T7', 'CN'];

        function pad2(n) { return n < 10 ? '0' + n : String(n); }
        function toIso(y, m, d) { return y + '-' + pad2(m + 1) + '-' + pad2(d); }
        function parseIso(val) {
            if (!val || !/^\d{4}-\d{2}-\d{2}$/.test(val)) return null;
            var p = val.split('-');
            return { y: parseInt(p[0], 10), m: parseInt(p[1], 10) - 1, d: parseInt(p[2], 10) };
        }

        function closePopover() {
            if (popover) {
                popover.remove();
                popover = null;
            }
            activeInput = null;
        }

        function positionPopover() {
            if (!popover || !activeInput) return;
            var anchor = activeInput.closest('[data-date-picker]') || activeInput.closest('.av-control') || activeInput;
            var rect = anchor.getBoundingClientRect();
            var popW = 304;
            var popH = popover.offsetHeight || 336;
            var vw = window.innerWidth;
            var vh = window.innerHeight;

            var left = rect.left;
            if (left + popW > vw - 12) left = Math.max(12, vw - popW - 12);
            if (left < 12) left = 12;

            var top = rect.bottom + 6;
            if (top + popH > vh - 12 && rect.top - popH - 6 > 12) {
                top = rect.top - popH - 6;
            }

            popover.style.left = Math.round(left) + 'px';
            popover.style.top = Math.round(top) + 'px';
        }

        function selectIso(iso) {
            if (!activeInput) return;
            activeInput.value = iso;
            activeInput.dispatchEvent(new Event('input', { bubbles: true }));
            activeInput.dispatchEvent(new Event('change', { bubbles: true }));
            closePopover();
        }

        function renderPopover() {
            if (!popover || !activeInput) return;
            var minIso = activeInput.min || '';
            var maxIso = activeInput.max || '';
            var selectedIso = activeInput.value || '';
            var now = new Date();
            var todayIso = toIso(now.getFullYear(), now.getMonth(), now.getDate());

            var minYear = minIso ? Math.min(viewYear, parseInt(minIso.slice(0, 4), 10) || 1950) : Math.min(viewYear - 5, 1950);
            var maxYear = maxIso ? Math.max(viewYear, parseInt(maxIso.slice(0, 4), 10) || 2040) : Math.max(viewYear + 10, 2035);

            var head = document.createElement('div');
            head.className = 'av-cal__head';

            var selects = document.createElement('div');
            selects.className = 'av-cal__selects';

            var monthSel = document.createElement('select');
            monthSel.className = 'av-cal__select av-cal__select--month';
            monthSel.setAttribute('aria-label', t('Chọn tháng', 'Select month'));
            monthLabels.forEach(function (label, idx) {
                var opt = document.createElement('option');
                opt.value = String(idx);
                opt.textContent = label;
                if (idx === viewMonth) opt.selected = true;
                monthSel.appendChild(opt);
            });
            monthSel.addEventListener('change', function () {
                viewMonth = parseInt(monthSel.value, 10);
                renderPopover();
            });

            var yearSel = document.createElement('select');
            yearSel.className = 'av-cal__select av-cal__select--year';
            yearSel.setAttribute('aria-label', t('Chọn năm', 'Select year'));
            for (var y = minYear; y <= maxYear; y++) {
                var yOpt = document.createElement('option');
                yOpt.value = String(y);
                yOpt.textContent = String(y);
                if (y === viewYear) yOpt.selected = true;
                yearSel.appendChild(yOpt);
            }
            yearSel.addEventListener('change', function () {
                viewYear = parseInt(yearSel.value, 10);
                renderPopover();
            });

            selects.appendChild(monthSel);
            selects.appendChild(yearSel);

            var nav = document.createElement('div');
            nav.className = 'av-cal__nav';

            var prevBtn = document.createElement('button');
            prevBtn.type = 'button';
            prevBtn.className = 'av-cal__nav-btn';
            prevBtn.setAttribute('aria-label', t('Tháng trước', 'Previous month'));
            prevBtn.textContent = '‹';
            prevBtn.addEventListener('click', function () {
                viewMonth--;
                if (viewMonth < 0) { viewMonth = 11; viewYear--; }
                renderPopover();
            });

            var nextBtn = document.createElement('button');
            nextBtn.type = 'button';
            nextBtn.className = 'av-cal__nav-btn';
            nextBtn.setAttribute('aria-label', t('Tháng sau', 'Next month'));
            nextBtn.textContent = '›';
            nextBtn.addEventListener('click', function () {
                viewMonth++;
                if (viewMonth > 11) { viewMonth = 0; viewYear++; }
                renderPopover();
            });

            nav.appendChild(prevBtn);
            nav.appendChild(nextBtn);
            head.appendChild(selects);
            head.appendChild(nav);

            var weekdays = document.createElement('div');
            weekdays.className = 'av-cal__weekdays';
            weekdayLabels.forEach(function (w) {
                var el = document.createElement('span');
                el.className = 'av-cal__weekday';
                el.textContent = w;
                weekdays.appendChild(el);
            });

            var days = document.createElement('div');
            days.className = 'av-cal__days';
            var firstOfMonth = new Date(viewYear, viewMonth, 1);
            var startOffset = (firstOfMonth.getDay() + 6) % 7; // Monday = 0
            var gridStart = new Date(viewYear, viewMonth, 1 - startOffset);

            for (var i = 0; i < 42; i++) {
                var d = new Date(gridStart.getFullYear(), gridStart.getMonth(), gridStart.getDate() + i);
                var iso = toIso(d.getFullYear(), d.getMonth(), d.getDate());
                var btn = document.createElement('button');
                btn.type = 'button';
                btn.className = 'av-cal__day';
                if (d.getMonth() !== viewMonth) btn.classList.add('is-outside');
                if (iso === todayIso) btn.classList.add('is-today');
                if (iso === selectedIso) btn.classList.add('is-selected');
                var isDisabled = (minIso && iso < minIso) || (maxIso && iso > maxIso);
                btn.disabled = Boolean(isDisabled);
                btn.textContent = String(d.getDate());
                (function (targetIso) {
                    btn.addEventListener('click', function () { selectIso(targetIso); });
                })(iso);
                days.appendChild(btn);
            }

            var foot = document.createElement('div');
            foot.className = 'av-cal__foot';

            var todayBtn = document.createElement('button');
            todayBtn.type = 'button';
            todayBtn.className = 'av-cal__foot-btn';
            todayBtn.textContent = t('Hôm nay', 'Today');
            todayBtn.disabled = Boolean((minIso && todayIso < minIso) || (maxIso && todayIso > maxIso));
            todayBtn.addEventListener('click', function () { selectIso(todayIso); });
            foot.appendChild(todayBtn);

            if (!activeInput.required) {
                var clearBtn = document.createElement('button');
                clearBtn.type = 'button';
                clearBtn.className = 'av-cal__foot-btn av-cal__foot-btn--muted';
                clearBtn.textContent = t('Xóa ngày', 'Clear');
                clearBtn.addEventListener('click', function () { selectIso(''); });
                foot.appendChild(clearBtn);
            }

            popover.innerHTML = '';
            popover.appendChild(head);
            popover.appendChild(weekdays);
            popover.appendChild(days);
            popover.appendChild(foot);
            positionPopover();
        }

        function openFor(input) {
            if (input.disabled || input.readOnly) return;
            if (activeInput === input && popover) {
                closePopover();
                return;
            }
            closePopover();
            activeInput = input;
            var parsed = parseIso(input.value) || parseIso(input.min);
            var fallback = new Date();
            viewYear = parsed ? parsed.y : fallback.getFullYear();
            viewMonth = parsed ? parsed.m : fallback.getMonth();

            popover = document.createElement('div');
            popover.className = 'av-cal';
            popover.setAttribute('role', 'dialog');
            popover.setAttribute('aria-label', t('Chọn ngày tháng', 'Choose date'));
            document.body.appendChild(popover);
            renderPopover();
        }

        inputs.forEach(function (input) {
            var wrapper = input.closest('[data-date-picker]') || input.closest('.av-control');
            input.addEventListener('mousedown', function (event) {
                event.preventDefault();
            });
            input.addEventListener('click', function (event) {
                event.preventDefault();
                event.stopPropagation();
                openFor(input);
            });
            input.addEventListener('keydown', function (event) {
                if (event.key === 'Enter' || event.key === ' ' || event.key === 'ArrowDown') {
                    event.preventDefault();
                    openFor(input);
                }
            });
            if (wrapper) {
                wrapper.addEventListener('click', function (event) {
                    if (event.target === input) return;
                    event.preventDefault();
                    event.stopPropagation();
                    openFor(input);
                });
            }
        });

        document.addEventListener('mousedown', function (event) {
            if (!popover) return;
            var target = event.target;
            if (popover.contains(target)) return;
            if (activeInput && (target === activeInput || (activeInput.closest('.av-control') && activeInput.closest('.av-control').contains(target)))) return;
            closePopover();
        });
        document.addEventListener('keydown', function (event) {
            if (event.key === 'Escape' && popover) closePopover();
        });
        window.addEventListener('resize', positionPopover);
        window.addEventListener('scroll', positionPopover, true);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
