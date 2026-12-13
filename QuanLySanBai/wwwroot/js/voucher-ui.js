(() => {
    window.initVoucherPage = function initVoucherPage(cfg) {
        const form = document.getElementById(cfg.formId);
        if (!form) return;

        const isEdit = Boolean(cfg.isEdit);
        const todayIso = cfg.todayIso;
        const monthNames = ['Tháng 1', 'Tháng 2', 'Tháng 3', 'Tháng 4', 'Tháng 5', 'Tháng 6', 'Tháng 7', 'Tháng 8', 'Tháng 9', 'Tháng 10', 'Tháng 11', 'Tháng 12'];

        const codeInp = document.getElementById(cfg.codeId);
        const titleInp = document.getElementById(cfg.titleId);
        const descInp = document.getElementById(cfg.descId);
        const typeSel = document.getElementById(cfg.typeId);
        const valInp = document.getElementById(cfg.valId);
        const valLabel = document.getElementById(cfg.valLabelId);
        const maxCol = document.getElementById(cfg.maxColId);
        const maxInp = document.getElementById(cfg.maxId);
        const minOrdInp = document.getElementById(cfg.minOrderId);
        const qtyInp = document.getElementById(cfg.qtyId);
        const perUserInp = document.getElementById(cfg.perUserId);
        const activeCb = document.getElementById(cfg.activeId);
        const genBtn = document.getElementById(cfg.genCodeId);
        const errBox = document.getElementById(cfg.errBoxId);
        const errTxt = document.getElementById(cfg.errTxtId);

        // Optional Admin fields
        const scopeSel = cfg.scopeId ? document.getElementById(cfg.scopeId) : null;
        const sponsorSel = cfg.sponsorId ? document.getElementById(cfg.sponsorId) : null;
        const facilityWrap = cfg.facilityWrapId ? document.getElementById(cfg.facilityWrapId) : null;
        const facilitySel = cfg.facilityId ? document.getElementById(cfg.facilityId) : null;
        const scopeHint = cfg.scopeHintId ? document.getElementById(cfg.scopeHintId) : null;
        const sponsorHint = cfg.sponsorHintId ? document.getElementById(cfg.sponsorHintId) : null;

        // Date+Time split pickers synced to hidden yyyy-MM-ddTHH:mm inputs
        const startHidden = document.getElementById(cfg.startHiddenId);
        const startDateDisp = document.getElementById(cfg.startDateDispId);
        const startDateBtn = document.getElementById(cfg.startDateBtnId);
        const startDatePop = document.getElementById(cfg.startDatePopId);
        const startTimeInp = document.getElementById(cfg.startTimeId);

        const endHidden = document.getElementById(cfg.endHiddenId);
        const endDateDisp = document.getElementById(cfg.endDateDispId);
        const endDateBtn = document.getElementById(cfg.endDateBtnId);
        const endDatePop = document.getElementById(cfg.endDatePopId);
        const endTimeInp = document.getElementById(cfg.endTimeId);

        // Low-peak controls
        const lowCb = document.getElementById(cfg.lowCbId);
        const lowGroup = document.getElementById(cfg.lowGroupId);
        const lowFrom = document.getElementById(cfg.lowFromId);
        const lowTo = document.getElementById(cfg.lowToId);

        // Preview nodes
        const prevCode = document.getElementById(cfg.prevCodeId);
        const prevBadge = document.getElementById(cfg.prevBadgeId);
        const prevTitle = document.getElementById(cfg.prevTitleId);
        const prevSummary = document.getElementById(cfg.prevSummaryId);
        const prevMeta = document.getElementById(cfg.prevMetaId);

        const fmtMoney = n => new Intl.NumberFormat('vi-VN').format(Math.round(n || 0)) + ' đ';
        const pad2 = n => String(n).padStart(2, '0');
        const parseIsoDate = s => {
            if (!s) return null;
            const [y, m, d] = s.split('-').map(Number);
            if (!y || !m || !d) return null;
            return new Date(y, m - 1, d);
        };
        const toIsoDate = dt => `${dt.getFullYear()}-${pad2(dt.getMonth() + 1)}-${pad2(dt.getDate())}`;
        const toVnDate = dt => `${pad2(dt.getDate())}/${pad2(dt.getMonth() + 1)}/${dt.getFullYear()}`;
        const hmToMins = (hm, isEnd) => {
            if (!hm || !/^\d{2}:\d{2}$/.test(hm)) return null;
            const [h, m] = hm.split(':').map(Number);
            if (isEnd && h === 0 && m === 0) return 1440;
            return h * 60 + m;
        };

        let startDateIso = (startHidden?.value || '').slice(0, 10) || todayIso;
        let endDateIso = (endHidden?.value || '').slice(0, 10) || todayIso;

        function syncDateTimeHidden() {
            const sTime = (startTimeInp?.value || '00:00').slice(0, 5);
            const eTime = (endTimeInp?.value || '23:59').slice(0, 5);
            const sDt = parseIsoDate(startDateIso) || parseIsoDate(todayIso);
            let eDt = parseIsoDate(endDateIso) || new Date(sDt);
            if (eDt < sDt) {
                eDt = new Date(sDt);
                endDateIso = toIsoDate(eDt);
            }
            startDateIso = toIsoDate(sDt);
            if (startDateDisp) startDateDisp.textContent = toVnDate(sDt);
            if (endDateDisp) endDateDisp.textContent = toVnDate(eDt);
            if (startHidden) startHidden.value = `${startDateIso}T${sTime}`;
            if (endHidden) endHidden.value = `${endDateIso}T${eTime}`;
        }

        function closeDatePops() {
            startDatePop?.classList.add('d-none');
            endDatePop?.classList.add('d-none');
            startDateBtn?.setAttribute('aria-expanded', 'false');
            endDateBtn?.setAttribute('aria-expanded', 'false');
        }

        function renderCal(pop, isEnd, minIso, viewDate) {
            const year = viewDate.getFullYear();
            const month = viewDate.getMonth();
            const minDt = parseIsoDate(minIso) || new Date(2020, 0, 1);
            const selectedIso = isEnd ? endDateIso : startDateIso;
            const firstDay = new Date(year, month, 1);
            const startOffset = (firstDay.getDay() + 6) % 7;
            const daysInMonth = new Date(year, month + 1, 0).getDate();
            const prevMonthLast = new Date(year, month, 0);
            const canPrev = prevMonthLast >= minDt;

            let html = `<div class="sb-dp-head">
                <button type="button" class="sb-dp-nav-btn" data-nav="-1" ${canPrev ? '' : 'disabled'} aria-label="Tháng trước">&#8249;</button>
                <div class="fw-bold small">${monthNames[month]} ${year}</div>
                <button type="button" class="sb-dp-nav-btn" data-nav="1" aria-label="Tháng sau">&#8250;</button>
            </div>
            <div class="sb-dp-weekdays"><span>T2</span><span>T3</span><span>T4</span><span>T5</span><span>T6</span><span>T7</span><span>CN</span></div>
            <div class="sb-dp-grid">`;
            for (let b = 0; b < startOffset; b++) html += '<span></span>';
            for (let d = 1; d <= daysInMonth; d++) {
                const dt = new Date(year, month, d);
                const iso = toIsoDate(dt);
                const disabled = dt < minDt;
                const cls = ['sb-dp-day', disabled ? 'is-disabled' : '', iso === selectedIso ? 'is-selected' : ''].filter(Boolean).join(' ');
                html += `<button type="button" class="${cls}" data-iso="${iso}" ${disabled ? 'disabled' : ''}>${d}</button>`;
            }
            html += '</div>';
            pop.innerHTML = html;

            pop.querySelectorAll('.sb-dp-nav-btn').forEach(nb => nb.addEventListener('click', e => {
                e.stopPropagation();
                renderCal(pop, isEnd, minIso, new Date(year, month + Number(nb.dataset.nav), 1));
            }));
            pop.querySelectorAll('.sb-dp-day[data-iso]').forEach(db => db.addEventListener('click', e => {
                e.stopPropagation();
                if (isEnd) endDateIso = db.dataset.iso;
                else startDateIso = db.dataset.iso;
                closeDatePops();
                validateAndPreview();
            }));
        }

        startDateBtn?.addEventListener('click', e => {
            e.stopPropagation();
            const open = !startDatePop.classList.contains('d-none');
            closeDatePops();
            if (!open) {
                const base = parseIsoDate(startDateIso) || parseIsoDate(todayIso);
                renderCal(startDatePop, false, '2020-01-01', new Date(base.getFullYear(), base.getMonth(), 1));
                startDatePop.classList.remove('d-none');
                startDateBtn.setAttribute('aria-expanded', 'true');
            }
        });
        endDateBtn?.addEventListener('click', e => {
            e.stopPropagation();
            const open = !endDatePop.classList.contains('d-none');
            closeDatePops();
            if (!open) {
                const base = parseIsoDate(endDateIso) || parseIsoDate(startDateIso);
                renderCal(endDatePop, true, startDateIso, new Date(base.getFullYear(), base.getMonth(), 1));
                endDatePop.classList.remove('d-none');
                endDateBtn.setAttribute('aria-expanded', 'true');
            }
        });
        document.addEventListener('click', e => {
            if (!e.target.closest('.sb-dp-wrap')) closeDatePops();
        });

        // Quick duration chips (+7d, +14d, +30d, +90d, weekend)
        form.querySelectorAll('[data-vc-dur]').forEach(btn => btn.addEventListener('click', () => {
            const mode = btn.dataset.vcDur;
            const sDt = parseIsoDate(startDateIso) || parseIsoDate(todayIso);
            if (mode === 'weekend') {
                const day = sDt.getDay(); // 0=CN..6=T7
                const satDiff = day === 6 ? 0 : (day === 0 ? 6 : 6 - day);
                const sat = new Date(sDt);
                sat.setDate(sat.getDate() + satDiff);
                const sun = new Date(sat);
                sun.setDate(sun.getDate() + 1);
                startDateIso = toIsoDate(sat);
                endDateIso = toIsoDate(sun);
            } else {
                const days = Number(mode || 30);
                const en = new Date(sDt);
                en.setDate(en.getDate() + days);
                endDateIso = toIsoDate(en);
            }
            if (startTimeInp) startTimeInp.value = '00:00';
            if (endTimeInp) endTimeInp.value = '23:59';
            form.querySelectorAll('[data-vc-dur]').forEach(b => b.classList.toggle('bg-dark', b === btn));
            form.querySelectorAll('[data-vc-dur]').forEach(b => b.classList.toggle('text-white', b === btn));
            validateAndPreview();
        }));

        // Discount Type UI + Value Quick Chips
        const valChipsHost = document.getElementById(cfg.valChipsId);
        function syncTypeUi() {
            if (!typeSel || !valInp || !maxInp) return;
            const isPct = typeSel.value === 'PHAN_TRAM';
            if (valLabel) valLabel.textContent = isPct ? 'Phần trăm giảm (%)' : 'Số tiền giảm (đ)';
            if (isPct) {
                valInp.max = '100';
                valInp.step = '1';
                valInp.placeholder = 'VD: 20';
                maxInp.disabled = false;
                maxCol?.classList.remove('d-none');
            } else {
                valInp.removeAttribute('max');
                valInp.step = '1000';
                valInp.placeholder = 'VD: 50000';
                maxInp.value = '';
                maxInp.disabled = true;
                maxCol?.classList.add('d-none');
            }
            if (valChipsHost) {
                const list = isPct
                    ? [{ v: 10, l: '10%' }, { v: 15, l: '15%' }, { v: 20, l: '20%' }, { v: 30, l: '30%' }, { v: 50, l: '50%' }]
                    : [{ v: 20000, l: '20k' }, { v: 50000, l: '50k' }, { v: 100000, l: '100k' }, { v: 200000, l: '200k' }];
                valChipsHost.innerHTML = list.map(x => `<button type="button" class="sb-slot-dur-chip" data-set-val="${x.v}">${x.l}</button>`).join('');
                valChipsHost.querySelectorAll('[data-set-val]').forEach(b => b.addEventListener('click', () => {
                    valInp.value = b.dataset.setVal;
                    validateAndPreview();
                }));
            }
        }

        form.querySelectorAll('[data-set-min-order]').forEach(btn => btn.addEventListener('click', () => {
            if (minOrdInp) minOrdInp.value = btn.dataset.setMinOrder;
            validateAndPreview();
        }));

        // Admin Scope + Sponsor helpers
        function syncAdminScope() {
            if (!scopeSel) return;
            const isFac = scopeSel.value === 'CO_SO';
            if (facilityWrap) facilityWrap.classList.toggle('d-none', !isFac);
            if (facilitySel) {
                facilitySel.disabled = !isFac;
                facilitySel.required = isFac;
                if (!isFac) facilitySel.value = '';
            }
            if (scopeHint) {
                scopeHint.textContent = isFac
                    ? 'Chỉ áp dụng cho khách đặt sân tại cơ sở được chọn.'
                    : 'Áp dụng cho tất cả cơ sở đã duyệt trên toàn sàn.';
            }
            if (sponsorHint && sponsorSel) {
                sponsorHint.textContent = sponsorSel.value === 'CO_SO'
                    ? 'Chi phí giảm giá trừ trực tiếp vào doanh thu của cơ sở.'
                    : 'Nền tảng Sân Bãi tài trợ chi phí giảm giá cho chiến dịch này.';
            }
            form.querySelectorAll('[data-scope-choice]').forEach(btn => {
                const on = btn.dataset.scopeChoice === scopeSel.value;
                btn.classList.toggle('active', on);
            });
        }

        form.querySelectorAll('[data-scope-choice]').forEach(btn => btn.addEventListener('click', () => {
            if (!scopeSel) return;
            scopeSel.value = btn.dataset.scopeChoice;
            if (scopeSel.value === 'TOAN_SAN' && sponsorSel && !isEdit) sponsorSel.value = 'SAN';
            if (scopeSel.value === 'CO_SO' && sponsorSel && !isEdit) sponsorSel.value = 'CO_SO';
            validateAndPreview();
        }));

        function syncLowPeakUi() {
            if (!lowCb || !lowGroup) return;
            const on = lowCb.checked;
            lowGroup.classList.toggle('d-none', !on);
            if (!on) {
                lowFrom?.setCustomValidity('');
                lowTo?.setCustomValidity('');
            }
        }

        // Quick 1-click campaign templates
        const templates = {
            lowpeak20: {
                code: 'THAPDIEM20',
                title: 'Giảm 20% khung giờ thấp điểm',
                type: 'PHAN_TRAM',
                val: 20,
                max: 50000,
                min: 100000,
                low: true,
                lowFrom: '05:00',
                lowTo: '16:00'
            },
            flat50k: {
                code: 'GIAM50K',
                title: 'Giảm ngay 50.000đ cho đơn từ 200k',
                type: 'SO_TIEN',
                val: 50000,
                max: '',
                min: 200000,
                low: false
            },
            newuser30k: {
                code: 'CHAOBA30K',
                title: 'Ưu đãi đặt sân giảm 30.000đ',
                type: 'SO_TIEN',
                val: 30000,
                max: '',
                min: 80000,
                low: false
            },
            weekend15: {
                code: 'CUOITUAN15',
                title: 'Flash Sale giảm 15% (tối đa 80k)',
                type: 'PHAN_TRAM',
                val: 15,
                max: 80000,
                min: 150000,
                low: false
            }
        };

        form.querySelectorAll('[data-vc-template]').forEach(btn => btn.addEventListener('click', () => {
            const tpl = templates[btn.dataset.vcTemplate];
            if (!tpl) return;
            form.querySelectorAll('[data-vc-template]').forEach(b => b.classList.toggle('active', b === btn));
            if (codeInp && (!isEdit || !codeInp.value.trim())) {
                const suffix = String(Math.floor(10 + Math.random() * 89));
                codeInp.value = isEdit ? codeInp.value : `${tpl.code}_${suffix}`;
            }
            if (titleInp && (!isEdit || !titleInp.value.trim())) titleInp.value = tpl.title;
            if (typeSel) typeSel.value = tpl.type;
            if (valInp) valInp.value = String(tpl.val);
            if (maxInp) maxInp.value = tpl.max === '' ? '' : String(tpl.max);
            if (minOrdInp) minOrdInp.value = String(tpl.min);
            if (lowCb) lowCb.checked = Boolean(tpl.low);
            if (tpl.low && lowFrom && lowTo) {
                lowFrom.value = tpl.lowFrom;
                lowTo.value = tpl.lowTo;
            }
            validateAndPreview();
        }));

        function updatePreview() {
            if (prevCode) prevCode.textContent = (codeInp?.value || '').trim().toUpperCase() || 'MÃ_VOUCHER';
            if (prevTitle) prevTitle.textContent = (titleInp?.value || '').trim() || 'Tên chương trình ưu đãi';
            if (prevBadge) {
                if (sponsorSel) {
                    prevBadge.textContent = sponsorSel.value === 'CO_SO' ? 'Cơ sở tài trợ' : 'Sân bãi tài trợ';
                } else {
                    const active = activeCb?.checked ?? true;
                    prevBadge.textContent = active ? 'Đang kích hoạt' : 'Đang tạm khóa';
                    prevBadge.className = `badge ${active ? 'bg-success text-white' : 'bg-secondary text-white'}`;
                }
            }
            if (prevSummary) {
                const isPct = typeSel?.value === 'PHAN_TRAM';
                const v = Number(valInp?.value || 0);
                const m = Number(maxInp?.value || 0);
                const minO = Number(minOrdInp?.value || 0);
                let disc = v > 0
                    ? (isPct ? `Giảm ${v}%${m > 0 ? ` (tối đa ${fmtMoney(m)})` : ''}` : `Giảm ${fmtMoney(v)}`)
                    : 'Chưa nhập mức giảm';
                if (scopeSel) {
                    const scTxt = scopeSel.value === 'CO_SO' && facilitySel?.value
                        ? (facilitySel.options[facilitySel.selectedIndex]?.text || 'Theo cơ sở')
                        : (scopeSel.value === 'CO_SO' ? 'Chọn cơ sở' : 'Toàn sàn');
                    disc += ` · ${scTxt}`;
                }
                if (minO > 0) disc += ` · Đơn từ ${fmtMoney(minO)}`;
                prevSummary.textContent = disc;
            }
            if (prevMeta) {
                const sDt = parseIsoDate(startDateIso);
                const eDt = parseIsoDate(endDateIso);
                const sHm = (startTimeInp?.value || '00:00').slice(0, 5);
                const eHm = (endTimeInp?.value || '23:59').slice(0, 5);
                const qty = Number(qtyInp?.value || 0);
                const perU = Number(perUserInp?.value || 1);
                let txt = sDt && eDt ? `${toVnDate(sDt)} ${sHm} → ${toVnDate(eDt)} ${eHm} · ${qty} lượt (${perU}/khách)` : '';
                if (lowCb?.checked) {
                    const lf = lowFrom?.value || '05:00';
                    const lt = lowTo?.value === '00:00' ? '24:00' : (lowTo?.value || '16:00');
                    txt += ` · Thấp điểm ${lf}–${lt}`;
                }
                prevMeta.textContent = txt;
            }
        }

        function validateAndPreview() {
            syncDateTimeHidden();
            syncAdminScope();
            syncTypeUi();
            syncLowPeakUi();
            updatePreview();

            let msg = '';
            [codeInp, valInp, perUserInp, lowFrom, lowTo].forEach(x => x?.setCustomValidity(''));

            const code = (codeInp?.value || '').trim().toUpperCase();
            if (code && !/^[A-Z0-9_-]{3,30}$/.test(code)) {
                msg = 'Mã voucher chỉ được gồm 3–30 ký tự chữ không dấu, số, dấu "-" hoặc "_".';
                codeInp?.setCustomValidity(msg);
            } else if (scopeSel?.value === 'CO_SO' && !facilitySel?.value) {
                msg = 'Khi chọn phạm vi Theo cơ sở, vui lòng chọn một cơ sở áp dụng.';
            } else if (typeSel?.value === 'PHAN_TRAM' && valInp?.value && Number(valInp.value) > 100) {
                msg = 'Phần trăm giảm không được vượt quá 100%.';
                valInp?.setCustomValidity(msg);
            } else if (qtyInp?.value && perUserInp?.value && Number(perUserInp.value) > Number(qtyInp.value)) {
                msg = 'Giới hạn mỗi khách không được vượt quá Tổng số lượt phát hành.';
                perUserInp?.setCustomValidity(msg);
            } else if (startHidden?.value && endHidden?.value && endHidden.value < startHidden.value) {
                msg = 'Thời gian kết thúc không được nhỏ hơn thời gian bắt đầu.';
            } else if (lowCb?.checked) {
                const hasFrom = Boolean(lowFrom?.value);
                const hasTo = Boolean(lowTo?.value);
                if (hasFrom !== hasTo) {
                    msg = 'Vui lòng nhập đầy đủ cả Từ giờ và Đến giờ thấp điểm (hoặc bỏ trống cả hai để dùng 05:00–16:00).';
                } else if (hasFrom && hasTo) {
                    const sM = hmToMins(lowFrom.value, false);
                    const eM = hmToMins(lowTo.value, true);
                    if (sM !== null && eM !== null && sM >= eM) {
                        msg = 'Khung giờ thấp điểm: Giờ bắt đầu phải nhỏ hơn Giờ kết thúc.';
                    }
                }
            }

            if (errBox && errTxt) {
                errTxt.textContent = msg;
                errBox.classList.toggle('d-none', !msg);
            }
            return !msg;
        }

        genBtn?.addEventListener('click', () => {
            const chars = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
            let s = 'SAN';
            for (let i = 0; i < 6; i++) s += chars[Math.floor(Math.random() * chars.length)];
            if (codeInp) codeInp.value = s;
            validateAndPreview();
        });

        codeInp?.addEventListener('input', () => {
            codeInp.value = codeInp.value.toUpperCase();
            validateAndPreview();
        });

        [titleInp, descInp, scopeSel, sponsorSel, facilitySel, typeSel, valInp, maxInp, minOrdInp, qtyInp, perUserInp, startTimeInp, endTimeInp, lowCb, lowFrom, lowTo, activeCb]
            .forEach(el => {
                el?.addEventListener('input', validateAndPreview);
                el?.addEventListener('change', validateAndPreview);
            });

        form.addEventListener('submit', e => {
            if (!validateAndPreview()) {
                e.preventDefault();
                errBox?.scrollIntoView({ behavior: 'smooth', block: 'center' });
            }
        });

        validateAndPreview();

        // Copy Voucher Code buttons
        document.querySelectorAll('.sb-vc-copy-btn').forEach(btn => btn.addEventListener('click', async () => {
            const code = btn.dataset.copyCode || '';
            if (!code) return;
            try {
                await navigator.clipboard.writeText(code);
                const old = btn.textContent;
                btn.textContent = '✓ Đã chép';
                setTimeout(() => { btn.textContent = old; }, 1400);
            } catch { }
        }));

        // Instant client filter (keyword + chip filters)
        const searchInp = document.getElementById(cfg.listSearchId);
        const stateSel = cfg.listStateSelId ? document.getElementById(cfg.listStateSelId) : null;
        const countTxt = document.getElementById(cfg.listCountId);
        const emptyBox = document.getElementById(cfg.listEmptyId);
        let activeChipState = '';
        let activeChipScope = '';

        function filterList() {
            const items = [...document.querySelectorAll('.sb-vc-item')];
            if (items.length === 0) return;
            const q = (searchInp?.value || '').trim().toLowerCase();
            const st = stateSel ? stateSel.value : activeChipState;
            let shown = 0;
            items.forEach(el => {
                const okQ = !q || (el.dataset.vcText || '').includes(q);
                const okSt = !st || (el.dataset.vcState || '') === st;
                const okSc = !activeChipScope || (el.dataset.vcScope || '') === activeChipScope;
                const ok = okQ && okSt && okSc;
                el.classList.toggle('d-none', !ok);
                if (ok) shown++;
            });
            if (countTxt) countTxt.textContent = `${shown} mã`;
            emptyBox?.classList.toggle('d-none', shown > 0);
        }

        searchInp?.addEventListener('input', filterList);
        stateSel?.addEventListener('change', filterList);
        document.querySelectorAll('[data-vc-filter-state]').forEach(btn => btn.addEventListener('click', () => {
            activeChipState = btn.dataset.vcFilterState || '';
            document.querySelectorAll('[data-vc-filter-state]').forEach(b => b.classList.toggle('active', b === btn));
            filterList();
        }));
        document.querySelectorAll('[data-vc-filter-scope]').forEach(btn => btn.addEventListener('click', () => {
            activeChipScope = btn.dataset.vcFilterScope || '';
            document.querySelectorAll('[data-vc-filter-scope]').forEach(b => b.classList.toggle('active', b === btn));
            filterList();
        }));

        // In-place AJAX ToggleActive (keeps scroll & instant status update)
        const csrf = document.querySelector('meta[name="request-verification-token"]')?.content || '';
        document.querySelectorAll('.sb-vc-toggle-form').forEach(tf => tf.addEventListener('submit', async e => {
            if (!csrf) return;
            e.preventDefault();
            const btn = tf.querySelector('button[type="submit"]');
            const card = tf.closest('.sb-vc-item');
            const activeInp = tf.querySelector('input[name="active"]');
            if (!btn || !card || !activeInp) return;
            btn.disabled = true;
            try {
                const res = await fetch(tf.action, {
                    method: 'POST',
                    body: new FormData(tf),
                    headers: { 'X-Requested-With': 'XMLHttpRequest' }
                });
                if (!res.ok) { tf.submit(); return; }
                const data = await res.json();
                const isNowActive = Boolean(data.active);
                activeInp.value = isNowActive ? 'False' : 'True';
                btn.textContent = isNowActive ? (cfg.lockLabel || 'Tạm khóa') : (cfg.unlockLabel || 'Mở lại');
                btn.className = `btn btn-sm ${isNowActive ? 'btn-outline-danger' : 'btn-outline-success'}`;
                const pill = card.querySelector('.sb-vc-status-pill');
                if (pill) {
                    if (!isNowActive) {
                        pill.textContent = 'Tạm khóa';
                        pill.className = 'sb-pill sb-pill-neutral sb-vc-status-pill';
                        card.dataset.vcState = 'paused';
                    } else {
                        const liveText = pill.dataset.liveText || 'Đang chạy';
                        const liveCls = pill.dataset.liveClass || 'sb-pill-success';
                        const liveKey = pill.dataset.liveKey || 'live';
                        pill.textContent = liveText;
                        pill.className = `sb-pill ${liveCls} sb-vc-status-pill`;
                        card.dataset.vcState = liveKey;
                    }
                }
                filterList();
            } catch {
                tf.submit();
            } finally {
                btn.disabled = false;
            }
        }));
    };
})();

