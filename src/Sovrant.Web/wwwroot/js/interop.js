window.sovrantInterop = {
    downloadText: function (name, text, type) {
        const url = URL.createObjectURL(new Blob([text], { type: type + ';charset=utf-8' }));
        const link = document.createElement('a');
        link.href = url;
        link.download = name;
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(function () { URL.revokeObjectURL(url); }, 1000);
    },
    // Phase 133 — [top, bottom, left, right, viewportHeight] of an element, for
    // placing the conversation-folder ⋯ menu outside the scrolling sidebar.
    rectOf: function (elementId) {
        const el = document.getElementById(elementId);
        if (!el) return null;
        const r = el.getBoundingClientRect();
        return [r.top, r.bottom, r.left, r.right, window.innerHeight];
    },

    // Help's jump list: bring a topic on the same page into view.
    scrollToElement: function (elementId) {
        document.getElementById(elementId)?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    },

    // A list that changes page (Activity) starts again from its top: scroll every scrolling ancestor of the element back up.
    scrollListToTop: function (elementId) {
        for (let e = document.getElementById(elementId); e; e = e.parentElement) {
            const oy = getComputedStyle(e).overflowY;
            if ((oy === 'auto' || oy === 'scroll') && e.scrollTop > 0) e.scrollTop = 0;
        }
    },

    // The top-bar search does not bind its value back from the server (that races with fast typing and eats
    // letters), so clearing it is done on the element itself.
    clearInput: function (elementId) {
        const el = document.getElementById(elementId);
        if (el) el.value = '';
    },

    scrollToBottom: function (elementId) {
        const el = document.getElementById(elementId);
        if (el) {
            el.scrollTop = el.scrollHeight;
        }
    },

    // Keeps the newest text in view while a reply streams in, unless the person has scrolled up to read.
    followBottom: function (elementId) {
        const el = document.getElementById(elementId);
        if (!el || el.followsBottom) return;
        el.followsBottom = true;
        let atBottom = true;
        el.addEventListener('scroll', () => { atBottom = el.scrollHeight - el.scrollTop - el.clientHeight < 20; }, { passive: true });
        new MutationObserver(() => { if (atBottom) el.scrollTop = el.scrollHeight; })
            .observe(el, { childList: true, subtree: true, characterData: true });
    },

    // "system" follows the computer's light or dark setting, also when it changes while the page is open.
    applyTheme: function () {
        const saved = this.getTheme();
        const light = saved === 'light' || (saved === 'system' && window.matchMedia('(prefers-color-scheme: light)').matches);
        document.documentElement.setAttribute('data-theme', light ? 'light' : 'dark');
    },

    setTheme: function (theme) {
        localStorage.setItem('sovrant-theme', theme);
        this.applyTheme();
    },

    getReduceMotion: function () {
        return localStorage.getItem('sovrant-reduce-motion') === 'true';
    },

    setReduceMotion: function (on) {
        localStorage.setItem('sovrant-reduce-motion', on ? 'true' : 'false');
        document.documentElement.toggleAttribute('data-reduce-motion', on);
    },

    getTheme: function () {
        return localStorage.getItem('sovrant-theme') || 'dark';
    },

    // Phase 149 — "?" (when you aren't typing) opens the keyboard shortcuts sheet.
    registerShortcutHelp: function (dotNetRef) {
        if (window.__sovrantShortcutHelp) return;
        window.__sovrantShortcutHelp = true;
        document.addEventListener('keydown', function (e) {
            if (e.key !== '?' || e.ctrlKey || e.metaKey || e.altKey) return;
            const t = e.target;
            const tag = t && t.tagName ? t.tagName.toLowerCase() : '';
            if (tag === 'input' || tag === 'textarea' || tag === 'select' || (t && t.isContentEditable)) return;
            e.preventDefault();
            dotNetRef.invokeMethodAsync('OnShowShortcuts');
        });
    },

    // Phase 149 — "/" focuses the top-bar search unless you're already typing somewhere.
    registerSlashSearch: function () {
        if (window.__sovrantSlashSearch) return;
        window.__sovrantSlashSearch = true;
        document.addEventListener('keydown', function (e) {
            if (e.key !== '/' || e.ctrlKey || e.metaKey || e.altKey) return;
            const t = e.target;
            const tag = t && t.tagName ? t.tagName.toLowerCase() : '';
            if (tag === 'input' || tag === 'textarea' || tag === 'select' || (t && t.isContentEditable)) return;
            const el = document.getElementById('global-search');
            if (!el) return;
            e.preventDefault();
            el.focus();
            el.select();
        });
    },

    // Phase 149 - two-key sequences that start with G ("G P" switch project, "G M" move, "G A" Chat/Agents, "G H" Home).
    // Only when you aren't typing; the second key must come within 1.2 seconds.
    registerGoSequences: function (dotNetRef) {
        if (window.__sovrantGoSeq) return;
        window.__sovrantGoSeq = true;
        let armedAt = 0;
        document.addEventListener('keydown', function (e) {
            if (e.ctrlKey || e.metaKey || e.altKey) return;
            const t = e.target;
            const tag = t && t.tagName ? t.tagName.toLowerCase() : '';
            if (tag === 'input' || tag === 'textarea' || tag === 'select' || (t && t.isContentEditable)) { armedAt = 0; return; }
            const key = e.key.toLowerCase();
            if (armedAt && Date.now() - armedAt < 1200) {
                armedAt = 0;
                if (key === 'p' || key === 'm' || key === 'a' || key === 'h') {
                    e.preventDefault();
                    dotNetRef.invokeMethodAsync('OnGoSequence', key);
                }
                return;
            }
            armedAt = key === 'g' && !e.shiftKey ? Date.now() : 0;
        });
    },

    registerCtrlK: function (dotNetRef) {
        document.addEventListener('keydown', function (e) {
            if ((e.ctrlKey || e.metaKey) && e.key === 'k') {
                e.preventDefault();
                dotNetRef.invokeMethodAsync('OnCtrlK');
            }
        });
    },

    getElementRect: function (element) {
        if (!element) return null;
        const r = element.getBoundingClientRect();
        return { top: r.top, left: r.left, width: r.width, height: r.height, bottom: r.bottom, right: r.right };
    },

    _dismissId: 0,
    _dismissHandlers: {},
    bindLightDismiss: function (triggerEl, ignoreSelector, dotNetRef, methodName) {
        const id = ++this._dismissId;
        const self = this;
        const handler = function (e) {
            const target = e.target;
            if (triggerEl && triggerEl.contains && triggerEl.contains(target)) return;
            if (ignoreSelector && target.closest && target.closest(ignoreSelector)) return;
            dotNetRef.invokeMethodAsync(methodName);
        };
        // Defer attach so the click that opened the dropdown doesn't immediately close it.
        setTimeout(function () { document.addEventListener('mousedown', handler); }, 0);
        this._dismissHandlers[id] = handler;
        return id;
    },
    unbindLightDismiss: function (id) {
        const handler = this._dismissHandlers[id];
        if (handler) {
            document.removeEventListener('mousedown', handler);
            delete this._dismissHandlers[id];
        }
    },

    initTextareaAutoResize: function (el) {
        if (!el) return;
        const resize = function () {
            el.style.height = 'auto';
            el.style.height = el.scrollHeight + 'px';
        };
        el.addEventListener('input', resize);
    },

    resetTextareaHeight: function (el) {
        if (!el) return;
        el.style.height = '';
    },

    _baseTitle: null,
    setTabTitlePrefix: function (prefix) {
        if (!this._baseTitle) this._baseTitle = document.title;
        document.title = prefix + (this._baseTitle || 'Sovrant');
    },
    clearTabTitlePrefix: function () {
        if (this._baseTitle) {
            document.title = this._baseTitle;
            this._baseTitle = null;
        }
    }
};

// Apply the saved theme and motion choice on load
sovrantInterop.applyTheme();
document.documentElement.toggleAttribute('data-reduce-motion', sovrantInterop.getReduceMotion());
window.matchMedia('(prefers-color-scheme: light)').addEventListener('change', function () { sovrantInterop.applyTheme(); });


// Phase 133 — Firefox only starts an HTML5 drag when dataTransfer has data; Blazor's
// @ondragstart doesn't set any, so do it for the conversation-folder rows here.
document.addEventListener('dragstart', function (e) {
    if (e.target && e.target.closest && e.target.closest('[data-sf-drag]') && e.dataTransfer) {
        e.dataTransfer.setData('text/plain', '');
        e.dataTransfer.effectAllowed = 'move';
    }
}, true);

// Phase 145 — keep this browser's sign-in alive while you're actually using it, and notice when it
// ends. Clicks inside the app travel over Blazor's WebSocket, which doesn't renew the sign-in cookie,
// so real keyboard/mouse/touch activity sends /auth/ping (at most once a minute). Every minute the
// page also asks /auth/status (which does not renew) so an idle or revoked tab goes to Sign in.
window.sovrantSignIn = {
    _last: 0,
    _started: false,
    start: function () {
        if (this._started) return;
        this._started = true;
        const self = this;
        self._last = Date.now();
        const onActivity = function () {
            const now = Date.now();
            if (now - self._last < 60000) return;
            self._last = now;
            self._check('/auth/ping', 'POST');
        };
        ['keydown', 'mousedown', 'touchstart', 'wheel'].forEach(function (e) {
            document.addEventListener(e, onActivity, { passive: true, capture: true });
        });
        setInterval(function () { self._check('/auth/status', 'GET'); }, 60000);
    },
    _check: function (url, method) {
        fetch(url, { method: method, credentials: 'same-origin', cache: 'no-store' })
            .then(function (r) {
                if (r.status !== 401) return;
                return r.json().catch(function () { return {}; }).then(function (j) {
                    const reason = j && j.reason && j.reason !== 'signedout' ? '?reason=' + encodeURIComponent(j.reason) : '';
                    location.href = '/login' + reason;
                });
            })
            .catch(function () { /* offline or restarting: try again next time */ });
    }
};

// Delegated here rather than as inline handlers, which the Content-Security-Policy refuses.
document.addEventListener('submit', e => {
    if (e.target.matches('[data-busy-on-submit]')) e.target.classList.add('busy');
});
document.addEventListener('click', e => {
    e.target.closest('[data-closes-menu]')?.closest('details')?.removeAttribute('open');
}, true);

// Copy buttons on code cards. One listener for the page: replies are plain HTML, and the content security policy
// does not run handlers written in it.
document.addEventListener('click', function (e) {
    const button = e.target instanceof Element ? e.target.closest('[data-copy-code]') : null;
    const code = button?.closest('.code-block-wrapper')?.querySelector('pre code');
    if (!code) return;
    navigator.clipboard.writeText(code.textContent).then(function () {
        button.textContent = 'Copied!';
        setTimeout(function () { button.textContent = 'Copy'; }, 1500);
    });
});

// The buttons on diagram cards, for the same reason.
(function () {
    let askForFix = null;

    // The page that can send a message to the model says so here; pass null when it goes away.
    window.sovrantDiagrams = { register: function (page) { askForFix = page; } };

    const shownImage = function (card) {
        return Array.from(card.querySelectorAll('.dg-drawing img')).find(function (img) { return img.offsetParent !== null; });
    };

    const toggleSource = function (card, button) {
        const drawing = card.querySelector('.dg-drawing');
        const source = card.querySelector('pre');
        drawing.hidden = !drawing.hidden;
        source.hidden = !drawing.hidden;
        button.textContent = drawing.hidden ? 'Show diagram' : 'Show source';
        card.querySelectorAll('[data-diagram="download"], [data-diagram="large"]').forEach(function (b) { b.hidden = drawing.hidden; });
    };

    // A PNG at twice the size, so that it opens anywhere and stays sharp in a document.
    const download = function (img) {
        const canvas = document.createElement('canvas');
        canvas.width = Number(img.getAttribute('width')) * 2;
        canvas.height = Number(img.getAttribute('height')) * 2;
        const context = canvas.getContext('2d');
        context.fillStyle = getComputedStyle(img.parentElement).backgroundColor;
        context.fillRect(0, 0, canvas.width, canvas.height);
        context.drawImage(img, 0, 0, canvas.width, canvas.height);
        canvas.toBlob(function (blob) {
            const link = document.createElement('a');
            link.href = URL.createObjectURL(blob);
            link.download = 'diagram.png';
            link.click();
            setTimeout(function () { URL.revokeObjectURL(link.href); }, 1000);
        });
    };

    const openLarge = function (img) {
        const dialog = document.createElement('dialog');
        dialog.className = 'dg-large';
        dialog.setAttribute('aria-label', 'Diagram');
        dialog.innerHTML = '<div class="dg-card-h"><span>Diagram</span><span class="dg-card-sp"></span><button type="button" class="btn-copy">Close</button></div><div class="dg-large-b"></div>';
        const large = img.cloneNode();
        dialog.lastElementChild.append(large);
        dialog.querySelector('button').addEventListener('click', function () { dialog.close(); });
        dialog.addEventListener('click', function (e) { if (e.target === dialog) dialog.close(); });
        dialog.addEventListener('close', function () { dialog.remove(); });
        document.body.append(dialog);
        dialog.showModal();

        // As large as fits, up to three times; one too big to fit keeps its own size and scrolls.
        const width = Number(img.getAttribute('width')), height = Number(img.getAttribute('height'));
        const room = dialog.lastElementChild;
        const scale = Math.min(3, Math.max(1, Math.min((room.clientWidth - 40) / width, (room.clientHeight - 40) / height)));
        large.style.width = width * scale + 'px';
        large.style.height = height * scale + 'px';
    };

    document.addEventListener('click', function (e) {
        const button = e.target instanceof Element ? e.target.closest('[data-diagram]') : null;
        const card = button?.closest('.dg-card');
        if (!card) return;
        switch (button.dataset.diagram) {
            case 'source': toggleSource(card, button); break;
            case 'copy':
                navigator.clipboard.writeText(card.querySelector('pre code').textContent).then(function () {
                    button.textContent = 'Copied!';
                    setTimeout(function () { button.textContent = 'Copy'; }, 1500);
                });
                break;
            case 'download': download(shownImage(card)); break;
            case 'large': openLarge(shownImage(card)); break;
            case 'fix': askForFix?.invokeMethodAsync('OnAskForDiagramFix', button.dataset.request); break;
        }
    });
})();

// The buttons on chart cards: replies are plain HTML, so one listener serves them all.
document.addEventListener('click', function (e) {
    const button = e.target instanceof Element ? e.target.closest('[data-chart]') : null;
    const card = button?.closest('.ch-card');
    if (!card) return;
    if (button.dataset.chart === 'copy') {
        navigator.clipboard.writeText(button.dataset.text).then(function () {
            button.textContent = 'Copied!';
            setTimeout(function () { button.textContent = 'Copy data'; }, 1500);
        });
        return;
    }
    const plot = card.querySelector('.ch-body');
    const table = card.querySelector('.ch-table');
    plot.hidden = !plot.hidden;
    table.hidden = !plot.hidden;
    button.textContent = plot.hidden ? 'Show chart' : 'Show table';
});

// Enter sends the message, so it must not also add a line: the line would come back to the page after the box was
// cleared, leaving the sent words waiting to be sent again. Shift+Enter still adds one.
document.addEventListener('keydown', function (e) {
    if (e.key === 'Enter' && !e.shiftKey && !e.isComposing && e.target && e.target.matches && e.target.matches('.composer-box textarea')) {
        e.preventDefault();
    }
}, true);

// Phase 102: talks to an integration's view, which runs in a frame with an origin of its own. Only the frame's own
// window is listened to, and it is given nothing but the tool call it was offered for. It can't act yet.
window.sovrantViews = (function () {
    const frames = new Map();

    window.addEventListener('message', function (e) {
        for (const [frame, view] of frames) {
            if (e.source === frame.contentWindow) {
                answer(frame, view, e.data);
                return;
            }
        }
    });

    function send(frame, message) {
        // The frame's origin is opaque, so it can't be named.
        frame.contentWindow.postMessage(Object.assign({ jsonrpc: '2.0' }, message), '*');
    }

    function answer(frame, view, message) {
        if (!message || message.jsonrpc !== '2.0' || typeof message.method !== 'string') return;
        const id = message.id;
        switch (message.method) {
            case 'ui/initialize':
                send(frame, { id: id, result: {
                    protocolVersion: '2026-01-26',
                    hostInfo: { name: 'Sovrant', version: '1' },
                    hostCapabilities: {},
                    hostContext: { theme: document.documentElement.dataset.theme === 'light' ? 'light' : 'dark', displayMode: 'inline', platform: 'web' }
                } });
                break;
            case 'ui/notifications/initialized':
                send(frame, { method: 'ui/notifications/tool-input', params: { arguments: view.input } });
                send(frame, { method: 'ui/notifications/tool-result', params: view.result });
                break;
            case 'ui/notifications/size-changed': {
                const height = Number(message.params && message.params.height);
                if (height > 0) frame.style.height = Math.min(Math.max(height, 80), 640) + 'px';
                break;
            }
            case 'ping':
                send(frame, { id: id, result: {} });
                break;
            default:
                if (id !== undefined) send(frame, { id: id, error: { code: -32601, message: "Sovrant doesn't allow this yet." } });
        }
    }

    return {
        attach: function (frame, inputJson, resultJson) {
            const view = { input: JSON.parse(inputJson), result: JSON.parse(resultJson), loads: 0 };
            frames.set(frame, view);
            // A view that moves to another page is no longer the one that was asked about.
            frame.addEventListener('load', function () {
                if (++view.loads > 1) {
                    frames.delete(frame);
                    frame.removeAttribute('src');
                    frame.srcdoc = '';
                }
            });
        },
        detach: function (frame) { frames.delete(frame); }
    };
})();
