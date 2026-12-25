// Talks to an integration's view in its sandboxed frame. The Desktop app embeds this same file.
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
                    hostCapabilities: view.caller ? { serverTools: {} } : {},
                    hostContext: { theme: view.theme || (document.documentElement.dataset.theme === 'light' ? 'light' : 'dark'), displayMode: 'inline', platform: view.platform === 'web' ? 'web' : 'desktop' }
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
            case 'tools/call': {
                if (id === undefined) return;
                const params = message.params || {};
                if (!view.caller || typeof params.name !== 'string') {
                    send(frame, { id: id, error: { code: -32601, message: "Sovrant doesn't allow this yet." } });
                    break;
                }
                // Sovrant decides what may run and asks the person, outside this frame.
                view.caller.invokeMethodAsync('CallTool', params.name, JSON.stringify(params.arguments || {}))
                    .then(function (answer) { if (frames.get(frame) === view) send(frame, { id: id, result: JSON.parse(answer) }); },
                        function () { if (frames.get(frame) === view) send(frame, { id: id, error: { code: -32603, message: 'Sovrant could not do this.' } }); });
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
        attach: function (frame, inputJson, resultJson, platform, theme, caller) {
            const view = { input: JSON.parse(inputJson), result: JSON.parse(resultJson), loads: 0, platform: platform || 'web', theme: theme, caller: caller };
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
