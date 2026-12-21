(() => {
    let pendingConfirmForm = null;
    const confirmModalEl = document.getElementById('sbConfirmModal');
    const confirmMessageEl = document.getElementById('sbConfirmMessage');
    const confirmOkBtn = document.getElementById('sbConfirmOk');

    if (confirmOkBtn) {
        confirmOkBtn.addEventListener('click', () => {
            const target = pendingConfirmForm;
            pendingConfirmForm = null;
            if (!target) return;
            target.dataset.confirmed = '1';
            if (confirmModalEl && window.bootstrap) {
                window.bootstrap.Modal.getOrCreateInstance(confirmModalEl).hide();
            }
            if (target.requestSubmit) target.requestSubmit();
            else target.submit();
        });
    }
    if (confirmModalEl) {
        confirmModalEl.addEventListener('hidden.bs.modal', () => {
            pendingConfirmForm = null;
        });
    }

    const sections = [...document.querySelectorAll('details.config-section')];
    const facilityInput = document.querySelector('details.config-section input[name="FacilityId"], details.config-section input[name="facilityId"], input[name="id"]');
    const sectionKey = 'config-section:' + (facilityInput?.value || (location.pathname + location.search));
    const lastSection = sessionStorage.getItem(sectionKey);
    if (lastSection && sections.some(s => s.querySelector('summary').textContent === lastSection)) {
        sections.forEach(section => { section.open = section.querySelector('summary').textContent === lastSection; });
    }
    sections.forEach(section => section.addEventListener('toggle', () => {
        if (section.open) sessionStorage.setItem(sectionKey, section.querySelector('summary').textContent);
    }));

    document.addEventListener('submit', event => {
        const form = event.target;
        const message = form.dataset.confirm;
        if (message && form.dataset.confirmed !== '1') {
            if (confirmModalEl && confirmMessageEl && window.bootstrap) {
                event.preventDefault();
                pendingConfirmForm = form;
                confirmMessageEl.textContent = message;
                window.bootstrap.Modal.getOrCreateInstance(confirmModalEl).show();
                return;
            }
            if (!window.confirm(message)) {
                event.preventDefault();
                return;
            }
        }
        delete form.dataset.confirmed;

        const section = form.closest('details.config-section');
        const summary = section?.querySelector('summary')?.textContent;
        if (summary) sessionStorage.setItem(sectionKey, summary);

        if (!form.hasAttribute('data-no-loading')) {
            setTimeout(() => {
                if (event.defaultPrevented) return;
                form.querySelectorAll('button[type="submit"], button:not([type])').forEach(b => {
                    b.disabled = true;
                    b.classList.add('is-loading');
                });
            }, 0);
        }
    });

    document.querySelectorAll('.alert[data-auto-dismiss]').forEach(el => {
        const ms = Number(el.dataset.autoDismiss || 5500);
        if (ms <= 0) return;
        setTimeout(() => {
            if (window.bootstrap && window.bootstrap.Alert) {
                window.bootstrap.Alert.getOrCreateInstance(el).close();
            } else {
                el.remove();
            }
        }, ms);
    });

    // Global 24h Vietnamese Time Picker upgrading <input type="time">
    const initTimePickers = (root = document) => {
        const pad2 = n => String(n).padStart(2, '0');
        const normalizeHm = val => {
            if (!val) return '';
            const m = String(val).trim().match(/^(\d{1,2}):(\d{2})(?::\d{2})?$/);
            if (!m) return '';
            const hh = Number(m[1]);
            const mm = Number(m[2]);
            if (hh < 0 || hh > 23 || mm < 0 || mm > 59) return '';
            return `${pad2(hh)}:${pad2(mm)}`;
        };
        const periodLabel = (hm, allow24) => {
            if (!hm) return 'Chưa chọn';
            if (hm === '00:00' && allow24) return 'Hết ngày';
            const h = Number(hm.slice(0, 2));
            if (h < 5) return 'Đêm khuya';
            if (h < 12) return 'Buổi sáng';
            if (h < 14) return 'Buổi trưa';
            if (h < 18) return 'Buổi chiều';
            return 'Buổi tối';
        };
        const closeAllPopovers = except => {
            document.querySelectorAll('.sb-tp-popover').forEach(pop => {
                if (pop !== except) {
                    pop.classList.add('d-none');
                    pop.closest('.sb-tp-wrap')?.querySelector('.sb-tp-trigger')?.setAttribute('aria-expanded', 'false');
                }
            });
        };

        if (!window.__sbTpDocBound) {
            window.__sbTpDocBound = true;
            document.addEventListener('click', e => {
                if (!e.target.closest('.sb-tp-wrap')) closeAllPopovers(null);
            });
            document.addEventListener('keydown', e => {
                if (e.key === 'Escape') closeAllPopovers(null);
            });
        }

        const clockSvg = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="9"/><polyline points="12 7 12 12 15.5 14"/></svg>';
        const valDesc = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value');

        root.querySelectorAll('input[type="time"]:not([data-native-time="1"]):not([data-sb-tp-ready="1"])').forEach(inp => {
            inp.dataset.sbTpReady = '1';
            const allow24 = inp.dataset.allow24 === '1' || /^(Close|End|GioThapDiemDen)$/i.test(inp.name || '');
            const isSm = inp.classList.contains('form-control-sm');
            const isReq = inp.hasAttribute('required');
            const customPresets = (inp.dataset.presets || '').split(',').map(s => s.trim()).filter(Boolean);
            const presets = customPresets.length > 0
                ? customPresets
                : (allow24
                    ? ['12:00', '17:00', '21:00', '22:00', '23:00', '24:00']
                    : ['05:00', '06:00', '07:00', '17:00', '18:00', '19:00']);

            const initialVal = normalizeHm(inp.value);
            inp.type = 'text';
            inp.tabIndex = -1;
            inp.setAttribute('aria-hidden', 'true');
            inp.autocomplete = 'off';
            inp.classList.add('sb-tp-native');
            if (initialVal) inp.value = initialVal;

            const wrap = document.createElement('div');
            wrap.className = 'sb-tp-wrap';
            inp.parentNode.insertBefore(wrap, inp);
            wrap.appendChild(inp);

            const trigger = document.createElement('button');
            trigger.type = 'button';
            trigger.className = 'sb-tp-trigger' + (isSm ? ' sb-tp-trigger-sm' : '');
            trigger.setAttribute('aria-expanded', 'false');
            trigger.innerHTML = `<span class="sb-tp-val-wrap"><span class="sb-tp-val is-empty">--:--</span></span><span class="sb-tp-ico">${clockSvg}</span>`;
            wrap.appendChild(trigger);

            const pop = document.createElement('div');
            pop.className = 'sb-tp-popover d-none';
            pop.innerHTML = `
                <div class="sb-tp-head">
                    <div class="sb-tp-preview">
                        <span class="sb-tp-preview-num">--:--</span>
                        <span class="sb-tp-preview-lbl">Chưa chọn</span>
                    </div>
                    <div class="sb-tp-head-actions">
                        ${isReq ? '' : '<button type="button" class="sb-tp-action-btn" data-tp-clear>Xóa</button>'}
                        <button type="button" class="sb-tp-done-btn" data-tp-done>Xong</button>
                    </div>
                </div>
                <div class="sb-tp-sec-lbl">Chọn nhanh</div>
                <div class="sb-tp-presets">
                    ${presets.map(p => {
                        const raw = p === '24:00' ? '00:00' : p;
                        const lbl = (p === '24:00' || (p === '00:00' && allow24)) ? '24:00' : p;
                        return `<button type="button" class="sb-tp-chip" data-tp-preset="${raw}">${lbl}</button>`;
                    }).join('')}
                </div>
                <div class="sb-tp-sec-lbl">Giờ (24h)</div>
                <div class="sb-tp-hours">
                    ${Array.from({ length: 24 }, (_, h) => {
                        const hh = pad2(h);
                        const cls = h < 5 ? 'sb-tp-cell is-offpeak' : 'sb-tp-cell';
                        return `<button type="button" class="${cls}" data-tp-hour="${hh}">${hh}</button>`;
                    }).join('')}
                </div>
                ${allow24 ? '<button type="button" class="sb-tp-midnight-btn" data-tp-preset="00:00">24:00 — Đóng cửa hết ngày</button>' : ''}
                <div class="sb-tp-sec-lbl">Phút</div>
                <div class="sb-tp-mins">
                    <button type="button" class="sb-tp-cell" data-tp-min="00">:00</button>
                    <button type="button" class="sb-tp-cell" data-tp-min="15">:15</button>
                    <button type="button" class="sb-tp-cell" data-tp-min="30">:30</button>
                    <button type="button" class="sb-tp-cell" data-tp-min="45">:45</button>
                    <select class="sb-tp-min-select" aria-label="Chọn phút lẻ">
                        ${Array.from({ length: 60 }, (_, m) => `<option value="${pad2(m)}">:${pad2(m)}</option>`).join('')}
                    </select>
                </div>`;
            wrap.appendChild(pop);

            const valWrap = trigger.querySelector('.sb-tp-val-wrap');
            const prevNum = pop.querySelector('.sb-tp-preview-num');
            const prevLbl = pop.querySelector('.sb-tp-preview-lbl');
            const minSelect = pop.querySelector('.sb-tp-min-select');

            const syncDisplay = () => {
                const hm = normalizeHm(valDesc ? valDesc.get.call(inp) : inp.value);
                const isMidnightEnd = allow24 && hm === '00:00';
                const shown = !hm ? '--:--' : (isMidnightEnd ? '24:00' : hm);

                if (!hm) {
                    valWrap.innerHTML = '<span class="sb-tp-val is-empty">--:--</span>';
                } else if (isMidnightEnd) {
                    valWrap.innerHTML = '<span class="sb-tp-val">24:00</span><span class="sb-tp-badge">Hết ngày</span>';
                } else {
                    valWrap.innerHTML = `<span class="sb-tp-val">${shown}</span>`;
                    trigger.classList.remove('is-invalid');
                }

                prevNum.textContent = shown;
                prevLbl.textContent = periodLabel(hm, allow24);

                const curH = hm && !isMidnightEnd ? hm.slice(0, 2) : '';
                const curM = hm && !isMidnightEnd ? hm.slice(3, 5) : '';
                pop.querySelectorAll('[data-tp-hour]').forEach(b => b.classList.toggle('is-active', b.dataset.tpHour === curH));
                pop.querySelectorAll('[data-tp-min]').forEach(b => b.classList.toggle('is-active', b.dataset.tpMin === curM));
                pop.querySelectorAll('[data-tp-preset]').forEach(b => b.classList.toggle('is-active', Boolean(hm) && b.dataset.tpPreset === hm));
                if (curM) minSelect.value = curM;

                wrap.classList.toggle('is-dimmed', inp.classList.contains('opacity-50') || inp.disabled);
                trigger.disabled = inp.disabled;
            };

            const commitValue = (hm, shouldClose) => {
                if (valDesc && valDesc.set) valDesc.set.call(inp, hm);
                else inp.value = hm;
                syncDisplay();
                inp.dispatchEvent(new Event('input', { bubbles: true }));
                inp.dispatchEvent(new Event('change', { bubbles: true }));
                if (shouldClose) closeAllPopovers(null);
            };

            const positionPopover = () => {
                pop.classList.remove('align-right', 'open-up');
                const tRect = trigger.getBoundingClientRect();
                const pW = pop.offsetWidth || 316;
                const pH = pop.offsetHeight || 340;
                if (tRect.left + pW > window.innerWidth - 12 && tRect.right - pW >= 8) {
                    pop.classList.add('align-right');
                }
                if (tRect.bottom + pH > window.innerHeight - 12 && tRect.top > pH + 16) {
                    pop.classList.add('open-up');
                }
            };

            const openPopover = () => {
                closeAllPopovers(pop);
                syncDisplay();
                pop.classList.remove('d-none');
                trigger.setAttribute('aria-expanded', 'true');
                positionPopover();
            };

            trigger.addEventListener('click', e => {
                e.stopPropagation();
                if (pop.classList.contains('d-none')) openPopover();
                else closeAllPopovers(null);
            });

            pop.addEventListener('click', e => {
                e.stopPropagation();
                const presetBtn = e.target.closest('[data-tp-preset]');
                if (presetBtn) {
                    commitValue(presetBtn.dataset.tpPreset, true);
                    return;
                }
                const hourBtn = e.target.closest('[data-tp-hour]');
                if (hourBtn) {
                    const cur = normalizeHm(inp.value);
                    const mm = cur && !(allow24 && cur === '00:00') ? cur.slice(3, 5) : '00';
                    commitValue(`${hourBtn.dataset.tpHour}:${mm}`, false);
                    return;
                }
                const minBtn = e.target.closest('[data-tp-min]');
                if (minBtn) {
                    const cur = normalizeHm(inp.value);
                    const hh = cur && !(allow24 && cur === '00:00') ? cur.slice(0, 2) : (allow24 ? '22' : '06');
                    commitValue(`${hh}:${minBtn.dataset.tpMin}`, true);
                    return;
                }
                if (e.target.closest('[data-tp-clear]')) {
                    commitValue('', true);
                    return;
                }
                if (e.target.closest('[data-tp-done]')) {
                    closeAllPopovers(null);
                }
            });

            minSelect.addEventListener('change', () => {
                const cur = normalizeHm(inp.value);
                const hh = cur && !(allow24 && cur === '00:00') ? cur.slice(0, 2) : (allow24 ? '22' : '06');
                commitValue(`${hh}:${minSelect.value}`, false);
            });

            if (valDesc && valDesc.get && valDesc.set) {
                Object.defineProperty(inp, 'value', {
                    configurable: true,
                    get() { return valDesc.get.call(inp); },
                    set(v) {
                        valDesc.set.call(inp, normalizeHm(v) || v || '');
                        syncDisplay();
                    }
                });
            }

            inp.addEventListener('change', syncDisplay);
            inp.addEventListener('invalid', e => {
                e.preventDefault();
                trigger.classList.add('is-invalid');
                openPopover();
            });

            new MutationObserver(syncDisplay).observe(inp, { attributes: true, attributeFilter: ['class', 'disabled'] });
            syncDisplay();
        });
    };
    window.sbInitTimePickers = initTimePickers;
    initTimePickers();

    // Global slim top progress bar for AJAX & same-page filter switches
    const sbTopProgress = (() => {
        let el = null;
        let hideTimer = null;
        const ensureEl = () => {
            if (!el) {
                el = document.getElementById('sbTopProgress');
                if (!el) {
                    el = document.createElement('div');
                    el.id = 'sbTopProgress';
                    el.className = 'sb-top-progress';
                    el.setAttribute('aria-hidden', 'true');
                    document.body.appendChild(el);
                }
            }
            return el;
        };
        return {
            start() {
                if (hideTimer) { clearTimeout(hideTimer); hideTimer = null; }
                const bar = ensureEl();
                bar.style.transition = 'none';
                bar.style.width = '0%';
                bar.classList.add('is-active');
                void bar.offsetWidth;
                bar.style.transition = '';
                bar.style.width = '72%';
            },
            done() {
                const bar = ensureEl();
                bar.style.width = '100%';
                if (hideTimer) clearTimeout(hideTimer);
                hideTimer = setTimeout(() => {
                    bar.classList.remove('is-active');
                    setTimeout(() => {
                        if (!bar.classList.contains('is-active')) bar.style.width = '0%';
                    }, 220);
                }, 140);
            }
        };
    })();
    window.sbTopProgress = sbTopProgress;

    // Global scroll-position retention for same-page filter tabs/chips/pagination
    const KEEP_SCROLL_KEY = 'sb:keepScroll';
    const filterLinkSelector = '.sb-status-chip[href], .sb-wallet-tab[href], .sb-slot-dur-chip[href], .nav-pills .nav-link[href], .pagination a.page-link[href], .sb-pagination a.sb-page-btn[href]';
    document.addEventListener('click', event => {
        if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
        const link = event.target.closest(filterLinkSelector);
        if (!link || link.closest('#courtsDynamicArea') || link.classList.contains('is-disabled')) return;
        const href = link.getAttribute('href');
        if (!href || href.startsWith('#')) return;
        try {
            const url = new URL(href, location.href);
            if (url.origin === location.origin && url.pathname === location.pathname) {
                sessionStorage.setItem(KEEP_SCROLL_KEY, JSON.stringify({
                    path: location.pathname,
                    y: window.scrollY,
                    ts: Date.now()
                }));
                sbTopProgress.start();
            }
        } catch { }
    });

    try {
        const raw = sessionStorage.getItem(KEEP_SCROLL_KEY);
        if (raw) {
            sessionStorage.removeItem(KEEP_SCROLL_KEY);
            const saved = JSON.parse(raw);
            if (saved && saved.path === location.pathname && typeof saved.y === 'number' && Date.now() - Number(saved.ts || 0) < 6000) {
                requestAnimationFrame(() => {
                    const maxY = Math.max(0, document.documentElement.scrollHeight - window.innerHeight);
                    window.scrollTo(0, Math.min(saved.y, maxY));
                    const mainEl = document.getElementById('main-content');
                    if (mainEl) {
                        mainEl.classList.remove('sb-just-loaded');
                        void mainEl.offsetWidth;
                        mainEl.classList.add('sb-just-loaded');
                    }
                    sbTopProgress.start();
                    setTimeout(() => sbTopProgress.done(), 120);
                });
            }
        }
    } catch { }

    // Password visibility eye toggle
    document.addEventListener('click', event => {
        const btn = event.target.closest('[data-pw-toggle]');
        if (!btn) return;
        const targetId = btn.dataset.pwToggle;
        const input = targetId ? document.getElementById(targetId) : btn.closest('.sb-pw-wrap')?.querySelector('input');
        if (!input) return;
        const reveal = input.type === 'password';
        input.type = reveal ? 'text' : 'password';
        btn.setAttribute('aria-pressed', reveal ? 'true' : 'false');
        btn.setAttribute('aria-label', reveal ? 'Ẩn mật khẩu' : 'Hiện mật khẩu');
        btn.querySelector('[data-eye-open]')?.classList.toggle('d-none', reveal);
        btn.querySelector('[data-eye-closed]')?.classList.toggle('d-none', !reveal);
    });
})();
