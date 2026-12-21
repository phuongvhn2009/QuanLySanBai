(() => {
    if (!window.signalR) return;
    const courtId = location.pathname.match(/^\/Courts\/Details\/(\d+)/i)?.[1]
        || (/^\/Courts\/Details$/i.test(location.pathname) ? new URLSearchParams(location.search).get('id') : null);
    const watchCourtsAttr = document.querySelector('[data-watch-courts]')?.dataset.watchCourts;
    const courtIds = Array.from(new Set([
        ...(courtId ? [Number(courtId)] : []),
        ...(watchCourtsAttr ? watchCourtsAttr.split(',').map(Number).filter(n => Number.isInteger(n) && n > 0) : [])
    ]));
    const qrOrderId = document.getElementById('qrCard')?.dataset.orderId;
    const orderId = qrOrderId
        || location.pathname.match(/^\/(?:Bookings|CoSo\/Orders)\/Details\/(\d+)/i)?.[1]
        || (/^\/(?:Bookings|CoSo\/Orders)\/Details$/i.test(location.pathname) ? new URLSearchParams(location.search).get('id') : null);
    const signedIn = document.body.dataset.signedIn === 'true';
    if (!signedIn && courtIds.length === 0) return;

    const csrfToken = document.querySelector('meta[name="request-verification-token"]')?.content || '';
    const notifBadge = document.getElementById('sbNotifBadge');
    const notifDropPill = document.getElementById('sbNotifDropUnreadPill');
    const notifList = document.getElementById('sbNotifDropdownList');
    const notifMarkAllBtn = document.getElementById('sbNotifMarkAllBtn');
    const notifMiniTabs = [...document.querySelectorAll('[data-notif-tab]')];
    const toastContainer = document.getElementById('sbNotifToastContainer');
    const seenNotifIds = new Set();
    let activeDropFilter = 'all';

    function notifTone(code) {
        switch (code) {
            case 'XAC_NHAN':
            case 'HOAN_TAT': return 'is-success';
            case 'HUY_DON': return 'is-danger';
            case 'DOI_LICH':
            case 'CHECK_IN': return 'is-warning';
            case 'DAT_SAN': return 'is-info';
            case 'DANH_GIA': return 'is-purple';
            default: return 'is-navy';
        }
    }

    function notifSvgMarkup(code, size = 16) {
        let inner = '<path d="M18 8A6 6 0 0 0 6 8c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.73 21a2 2 0 0 1-3.46 0"/>';
        if (code === 'XAC_NHAN' || code === 'HOAN_TAT') inner = '<circle cx="12" cy="12" r="9"/><path d="m9 12 2 2 4-4"/>';
        else if (code === 'HUY_DON') inner = '<circle cx="12" cy="12" r="9"/><path d="m15 9-6 6M9 9l6 6"/>';
        else if (code === 'DOI_LICH' || code === 'CHECK_IN') inner = '<circle cx="12" cy="12" r="9"/><polyline points="12 7 12 12 15 14"/>';
        else if (code === 'DAT_SAN') inner = '<rect x="3" y="4" width="18" height="18" rx="2"/><line x1="16" y1="2" x2="16" y2="6"/><line x1="8" y1="2" x2="8" y2="6"/><line x1="3" y1="10" x2="21" y2="10"/>';
        else if (code === 'DANH_GIA') inner = '<polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2"/>';
        return `<svg width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${inner}</svg>`;
    }

    function applyDropFilter() {
        if (!notifList) return;
        notifList.querySelector('.sb-notif-filter-empty')?.remove();
        const items = [...notifList.querySelectorAll('.sb-notif-dropdown-item')];
        if (items.length === 0) return;
        let visibleCount = 0;
        items.forEach(el => {
            const hide = activeDropFilter === 'unread' && el.dataset.notifRead === 'true';
            el.classList.toggle('d-none', hide);
            if (!hide) visibleCount++;
        });
        if (visibleCount === 0 && activeDropFilter === 'unread') {
            const empty = document.createElement('div');
            empty.className = 'px-3 py-4 text-center text-muted small sb-notif-filter-empty';
            empty.textContent = 'Không còn thông báo nào chưa đọc.';
            notifList.append(empty);
        }
    }

    notifMiniTabs.forEach(tab => tab.addEventListener('click', () => {
        activeDropFilter = tab.dataset.notifTab || 'all';
        notifMiniTabs.forEach(t => t.classList.toggle('active', t === tab));
        applyDropFilter();
    }));

    function updateNotifBadge(count) {
        if (!notifBadge) return;
        const safeCount = Math.max(0, Number(count) || 0);
        notifBadge.dataset.count = String(safeCount);
        notifBadge.textContent = safeCount > 99 ? '99+' : String(safeCount);
        notifBadge.classList.toggle('d-none', safeCount === 0);
        if (notifDropPill) {
            notifDropPill.textContent = `${safeCount} mới`;
            notifDropPill.classList.toggle('d-none', safeCount === 0);
        }
        if (notifMarkAllBtn) notifMarkAllBtn.classList.toggle('d-none', safeCount === 0);
    }

    function normalizeNotifUrl(url) {
        if (!url) return null;
        const trimmed = String(url).trim();
        const qIdx = trimmed.indexOf('?');
        const path = (qIdx >= 0 ? trimmed.slice(0, qIdx) : trimmed).replace(/\/+$/, '');
        const lower = path.toLowerCase();
        const target = lower === '/coso/reports/reconciliation' ? '/CoSo/Reports'
            : lower === '/admin/reports/reconciliation' ? '/Admin/Reports'
            : null;
        if (!target) return trimmed;
        const params = new URLSearchParams(qIdx >= 0 ? trimmed.slice(qIdx + 1) : '');
        params.set('tab', 'reconciliation');
        return `${target}?${params.toString()}`;
    }

    function buildDropdownItem(item) {
        const tone = notifTone(item.loaiThongBao);
        const a = document.createElement('a');
        a.href = normalizeNotifUrl(item.duongDanDieuHuong) || '/ThongBao';
        a.className = 'sb-notif-dropdown-item' + (item.daDoc ? '' : ' is-unread');
        a.dataset.notifId = String(item.id);
        a.dataset.notifRead = item.daDoc ? 'true' : 'false';

        const ico = document.createElement('span');
        ico.className = `sb-notif-ico ${tone}`;
        ico.setAttribute('aria-hidden', 'true');
        ico.innerHTML = notifSvgMarkup(item.loaiThongBao, 16);

        const content = document.createElement('div');
        content.className = 'flex-grow-1 min-w-0';

        const titleRow = document.createElement('div');
        titleRow.className = 'd-flex justify-content-between align-items-start gap-2 mb-1';
        const title = document.createElement('div');
        title.className = 'fw-semibold small text-dark text-break lh-sm';
        title.textContent = item.tieuDe || '';
        titleRow.append(title);
        if (!item.daDoc) {
            const dot = document.createElement('span');
            dot.className = 'sb-notif-unread-dot mt-1';
            dot.setAttribute('aria-label', 'Chưa đọc');
            titleRow.append(dot);
        }

        const body = document.createElement('div');
        body.className = 'text-muted small sb-notif-snippet text-break mb-1';
        body.textContent = item.noiDung || '';

        const metaRow = document.createElement('div');
        metaRow.className = 'd-flex align-items-center justify-content-between gap-2';
        const pill = document.createElement('span');
        pill.className = `sb-notif-type-pill ${tone}`;
        pill.textContent = item.nhanLoai || 'Thông báo';
        const time = document.createElement('span');
        time.className = 'text-muted';
        time.style.fontSize = '.71rem';
        time.title = item.thoiGianHienThi || '';
        time.textContent = item.thoiGianTuongDoi || item.thoiGianHienThi || '';
        metaRow.append(pill, time);

        content.append(titleRow, body, metaRow);
        a.append(ico, content);
        return a;
    }

    function renderDropdownItems(items) {
        if (!notifList) return;
        notifList.replaceChildren();
        if (!Array.isArray(items) || items.length === 0) {
            const empty = document.createElement('div');
            empty.className = 'px-3 py-4 text-center text-muted small sb-notif-empty';
            empty.textContent = 'Chưa có thông báo nào.';
            notifList.append(empty);
            return;
        }
        for (const item of items.slice(0, 8)) notifList.append(buildDropdownItem(item));
        applyDropFilter();
    }

    function prependNotification(item) {
        if (!notifList || !item) return;
        notifList.querySelector('.sb-notif-empty')?.remove();
        notifList.querySelector('.sb-notif-filter-empty')?.remove();
        notifList.querySelector(`[data-notif-id="${item.id}"]`)?.remove();
        notifList.prepend(buildDropdownItem(item));
        while (notifList.children.length > 8) notifList.lastElementChild?.remove();
        applyDropFilter();
    }

    function showNotifToast(item) {
        if (!toastContainer || !window.bootstrap?.Toast || !item) return;
        const tone = notifTone(item.loaiThongBao);
        const toastEl = document.createElement('div');
        toastEl.className = `toast border-0 sb-toast-card ${tone}`;
        toastEl.setAttribute('role', 'status');
        toastEl.setAttribute('aria-live', 'polite');
        toastEl.setAttribute('aria-atomic', 'true');

        const wrap = document.createElement('div');
        wrap.className = 'p-3 d-flex align-items-start gap-2';

        const ico = document.createElement('span');
        ico.className = `sb-notif-ico ${tone}`;
        ico.setAttribute('aria-hidden', 'true');
        ico.innerHTML = notifSvgMarkup(item.loaiThongBao, 17);

        const body = document.createElement('div');
        body.className = 'flex-grow-1 min-w-0';

        const head = document.createElement('div');
        head.className = 'd-flex justify-content-between align-items-start gap-2 mb-1';
        const pill = document.createElement('span');
        pill.className = `sb-notif-type-pill ${tone}`;
        pill.textContent = item.nhanLoai || 'Thông báo';
        const closeBtn = document.createElement('button');
        closeBtn.type = 'button';
        closeBtn.className = 'btn-close';
        closeBtn.style.fontSize = '.65rem';
        closeBtn.setAttribute('data-bs-dismiss', 'toast');
        closeBtn.setAttribute('aria-label', 'Đóng');
        head.append(pill, closeBtn);

        const titleEl = document.createElement('div');
        titleEl.className = 'fw-bold small text-dark text-break mb-1';
        titleEl.textContent = item.tieuDe || 'Thông báo mới';

        const textEl = document.createElement('div');
        textEl.className = 'text-muted small text-break';
        textEl.textContent = item.noiDung || '';

        body.append(head, titleEl, textEl);
        if (item.duongDanDieuHuong) {
            const linkEl = document.createElement('a');
            linkEl.href = normalizeNotifUrl(item.duongDanDieuHuong);
            linkEl.className = 'd-inline-block mt-2 small fw-semibold text-decoration-none';
            linkEl.textContent = 'Xem chi tiết →';
            linkEl.addEventListener('click', () => markNotifRead(item.id, true));
            body.append(linkEl);
        }

        wrap.append(ico, body);
        toastEl.append(wrap);
        toastContainer.append(toastEl);
        const toast = new bootstrap.Toast(toastEl, { delay: 5500, autohide: true });
        toastEl.addEventListener('hidden.bs.toast', () => toastEl.remove());
        toast.show();
    }

    async function markNotifRead(id, keepalive = false) {
        if (!id || !csrfToken) return;
        try {
            const res = await fetch(`/ThongBao/Doc/${id}`, {
                method: 'POST',
                keepalive,
                headers: {
                    'RequestVerificationToken': csrfToken,
                    'X-Requested-With': 'XMLHttpRequest'
                }
            });
            if (res.ok) {
                const data = await res.json();
                updateNotifBadge(data.unreadCount);
            }
        } catch { }
    }

    async function syncSummary() {
        if (!signedIn || !notifBadge) return;
        try {
            const res = await fetch('/ThongBao/TomTat', { headers: { 'X-Requested-With': 'XMLHttpRequest' } });
            if (!res.ok) return;
            const data = await res.json();
            updateNotifBadge(data.unreadCount);
            renderDropdownItems(data.items);
        } catch { }
    }

    if (signedIn && notifList) {
        notifList.addEventListener('click', event => {
            const link = event.target.closest('[data-notif-id]');
            if (!link || link.dataset.notifRead === 'true') return;
            link.dataset.notifRead = 'true';
            link.classList.remove('is-unread');
            link.querySelector('.sb-notif-unread-dot')?.remove();
            const current = Number(notifBadge?.dataset.count || 0);
            if (current > 0) updateNotifBadge(current - 1);
            markNotifRead(Number(link.dataset.notifId), true);
            applyDropFilter();
        });
    }

    if (signedIn && notifMarkAllBtn) {
        notifMarkAllBtn.addEventListener('click', async () => {
            if (!csrfToken) return;
            try {
                const res = await fetch('/ThongBao/DocTatCa', {
                    method: 'POST',
                    headers: {
                        'RequestVerificationToken': csrfToken,
                        'X-Requested-With': 'XMLHttpRequest'
                    }
                });
                if (!res.ok) return;
                updateNotifBadge(0);
                notifList?.querySelectorAll('.sb-notif-dropdown-item.is-unread').forEach(el => {
                    el.classList.remove('is-unread');
                    el.dataset.notifRead = 'true';
                    el.querySelector('.sb-notif-unread-dot')?.remove();
                });
                applyDropFilter();
            } catch { }
        });
    }

    const connection = new signalR.HubConnectionBuilder().withUrl('/updates').withAutomaticReconnect().build();
    let timer;
    let dirty = false;
    let connectedBefore = false;
    document.addEventListener('input', event => { if (event.target.closest('form[method="post"]')) dirty = true; });
    function refresh(force = false) {
        if (!force && window.__sbSkipNextRefreshUntil && Date.now() < window.__sbSkipNextRefreshUntil) return;
        if (force || !dirty) {
            clearTimeout(timer);
            timer = setTimeout(() => location.reload(), 300);
        } else if (!document.getElementById('realtime-refresh')) {
            const notice = document.createElement('div');
            notice.id = 'realtime-refresh';
            notice.className = 'alert alert-info';
            notice.setAttribute('role', 'status');
            notice.append('Dữ liệu đã thay đổi. ');
            const button = document.createElement('button');
            button.type = 'button';
            button.className = 'btn btn-outline-primary';
            button.textContent = 'Tải dữ liệu mới';
            button.onclick = () => location.reload();
            notice.append(button);
            document.querySelector('main')?.prepend(notice);
        }
    }
    connection.on('PermissionsChanged', () => refresh(true));
    connection.on('CalendarChanged', () => refresh());
    connection.on('PaymentChanged', () => {
        if (/^\/(?:Bookings|Wallet|ThanhToan|CoSo\/Orders)/i.test(location.pathname)) refresh();
    });
    if (signedIn) {
        connection.on('ThongBaoMoi', item => {
            if (!item || seenNotifIds.has(item.id)) return;
            seenNotifIds.add(item.id);
            updateNotifBadge(item.unreadCount);
            prependNotification(item);
            showNotifToast(item);
        });
    }
    connection.onreconnected(() => {
        refresh();
        if (signedIn) syncSummary();
    });
    connection.onclose(() => setTimeout(start, 5000));
    async function start() {
        try {
            await connection.start();
            for (const id of courtIds) await connection.invoke('WatchCourt', id);
            if (signedIn && orderId) await connection.invoke('WatchOrder', Number(orderId));
            if (connectedBefore) {
                refresh();
                if (signedIn) syncSummary();
            }
            connectedBefore = true;
        } catch { if (connection.state === signalR.HubConnectionState.Disconnected) setTimeout(start, 5000); }
    }
    // Refresh after returning to a suspended tab, including notifications missed offline.
    document.addEventListener('visibilitychange', () => {
        if (!document.hidden) {
            refresh();
            if (signedIn) syncSummary();
        }
    });
    start();
})();
