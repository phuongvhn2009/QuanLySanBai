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
    const notifList = document.getElementById('sbNotifDropdownList');
    const notifMarkAllBtn = document.getElementById('sbNotifMarkAllBtn');
    const toastContainer = document.getElementById('sbNotifToastContainer');
    const seenNotifIds = new Set();

    function updateNotifBadge(count) {
        if (!notifBadge) return;
        const safeCount = Math.max(0, Number(count) || 0);
        notifBadge.dataset.count = String(safeCount);
        notifBadge.textContent = safeCount > 99 ? '99+' : String(safeCount);
        notifBadge.classList.toggle('d-none', safeCount === 0);
        if (notifMarkAllBtn) notifMarkAllBtn.classList.toggle('d-none', safeCount === 0);
    }

    function buildDropdownItem(item) {
        const a = document.createElement('a');
        a.href = item.duongDanDieuHuong || '/ThongBao';
        a.className = 'sb-notif-dropdown-item' + (item.daDoc ? '' : ' is-unread');
        a.dataset.notifId = String(item.id);
        a.dataset.notifRead = item.daDoc ? 'true' : 'false';

        const top = document.createElement('div');
        top.className = 'd-flex justify-content-between align-items-center gap-2 mb-1';
        const badge = document.createElement('span');
        badge.className = 'badge text-bg-light border text-dark';
        badge.textContent = item.nhanLoai || 'Thông báo';
        const time = document.createElement('span');
        time.className = 'text-muted';
        time.style.fontSize = '.72rem';
        time.textContent = item.thoiGianHienThi || '';
        top.append(badge, time);

        const title = document.createElement('div');
        title.className = 'fw-semibold small text-dark text-break';
        title.textContent = item.tieuDe || '';

        const body = document.createElement('div');
        body.className = 'text-muted small sb-notif-snippet text-break';
        body.textContent = item.noiDung || '';

        a.append(top, title, body);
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
        for (const item of items.slice(0, 5)) notifList.append(buildDropdownItem(item));
    }

    function prependNotification(item) {
        if (!notifList || !item) return;
        notifList.querySelector('.sb-notif-empty')?.remove();
        notifList.querySelector(`[data-notif-id="${item.id}"]`)?.remove();
        notifList.prepend(buildDropdownItem(item));
        while (notifList.children.length > 5) notifList.lastElementChild?.remove();
    }

    function showNotifToast(item) {
        if (!toastContainer || !window.bootstrap?.Toast || !item) return;
        const toastEl = document.createElement('div');
        toastEl.className = 'toast border-0 shadow sb-toast-alert';
        toastEl.setAttribute('role', 'status');
        toastEl.setAttribute('aria-live', 'polite');
        toastEl.setAttribute('aria-atomic', 'true');

        const header = document.createElement('div');
        header.className = 'toast-header';
        const dot = document.createElement('span');
        dot.className = 'sb-notif-unread-dot me-2';
        const titleEl = document.createElement('strong');
        titleEl.className = 'me-auto text-truncate';
        titleEl.textContent = item.tieuDe || 'Thông báo mới';
        const timeEl = document.createElement('small');
        timeEl.className = 'text-muted ms-2';
        timeEl.textContent = item.nhanLoai || '';
        const closeBtn = document.createElement('button');
        closeBtn.type = 'button';
        closeBtn.className = 'btn-close';
        closeBtn.setAttribute('data-bs-dismiss', 'toast');
        closeBtn.setAttribute('aria-label', 'Đóng');
        header.append(dot, titleEl, timeEl, closeBtn);

        const bodyEl = document.createElement('div');
        bodyEl.className = 'toast-body small';
        const textEl = document.createElement('div');
        textEl.className = 'text-break';
        textEl.textContent = item.noiDung || '';
        bodyEl.append(textEl);
        if (item.duongDanDieuHuong) {
            const linkEl = document.createElement('a');
            linkEl.href = item.duongDanDieuHuong;
            linkEl.className = 'd-inline-block mt-1 fw-semibold text-decoration-none';
            linkEl.textContent = 'Xem chi tiết →';
            linkEl.addEventListener('click', () => markNotifRead(item.id, true));
            bodyEl.append(linkEl);
        }

        toastEl.append(header, bodyEl);
        toastContainer.append(toastEl);
        const toast = new bootstrap.Toast(toastEl, { delay: 5000, autohide: true });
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
            const current = Number(notifBadge?.dataset.count || 0);
            if (current > 0) updateNotifBadge(current - 1);
            markNotifRead(Number(link.dataset.notifId), true);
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
                });
            } catch { }
        });
    }

    const connection = new signalR.HubConnectionBuilder().withUrl('/updates').withAutomaticReconnect().build();
    let timer;
    let dirty = false;
    let connectedBefore = false;
    document.addEventListener('input', event => { if (event.target.closest('form[method="post"]')) dirty = true; });
    function refresh(force = false) {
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
