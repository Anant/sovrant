// Voice input: records the microphone and hands Blazor 16 kHz, 16-bit mono audio.
// The recording lives only in memory, here and on the Web server.
window.sovrantVoice = (function () {
    const rate = 16000, limitSeconds = 120;
    let current = null, wanted = 0;

    function release(recording) {
        clearInterval(recording.timer);
        recording.node.port.onmessage = null;
        recording.media.getTracks().forEach(t => t.stop());
        recording.context.close().catch(() => { });
    }

    async function start(owner) {
        cancel();
        const ticket = ++wanted;
        // Browsers only give a page the microphone on https or localhost.
        if (!window.isSecureContext || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) return 'insecure';
        let media, context;
        try {
            media = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true } });
            context = new AudioContext();
            await context.audioWorklet.addModule('js/voice-worklet.js');
            await context.resume();
        } catch (error) {
            if (media) media.getTracks().forEach(t => t.stop());
            if (context) context.close().catch(() => { });
            return 'blocked';
        }
        if (ticket !== wanted) { // cancelled while the browser was asking
            media.getTracks().forEach(t => t.stop());
            context.close().catch(() => { });
            return 'cancelled';
        }

        const node = new AudioWorkletNode(context, 'sovrant-capture');
        const silent = context.createGain();
        silent.gain.value = 0;
        context.createMediaStreamSource(media).connect(node);
        node.connect(silent).connect(context.destination); // keeps the node running without playing anything

        const recording = { media, context, node, chunks: [], length: 0, peak: 0, levels: [], started: performance.now() };
        node.port.onmessage = e => {
            if (recording.length >= context.sampleRate * limitSeconds) return;
            recording.chunks.push(e.data);
            recording.length += e.data.length;
            for (const v of e.data) recording.peak = Math.max(recording.peak, Math.abs(v));
        };
        recording.timer = setInterval(() => {
            const seconds = Math.floor((performance.now() - recording.started) / 1000);
            const time = document.getElementById('voice-time');
            if (time) time.textContent = Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0');
            recording.levels.push(Math.min(1, Math.sqrt(recording.peak) * 1.4));
            recording.peak = 0;
            const bars = document.querySelectorAll('#voice-bars i');
            const levels = recording.levels.slice(-bars.length);
            bars.forEach((bar, i) => { bar.style.height = Math.max(3, Math.round((levels[i] || 0) * 20)) + 'px'; });
            if (seconds >= limitSeconds) {
                clearInterval(recording.timer);
                owner.invokeMethodAsync('OnVoiceLimit').catch(() => { });
            }
        }, 100);
        current = recording;
        return 'ok';
    }

    async function stop() {
        const recording = current;
        current = null;
        if (!recording) return new Uint8Array(0);
        release(recording);
        if (!recording.length) return new Uint8Array(0);

        const frames = Math.ceil(recording.length * rate / recording.context.sampleRate);
        const offline = new OfflineAudioContext(1, frames, rate);
        const buffer = offline.createBuffer(1, recording.length, recording.context.sampleRate);
        let at = 0;
        for (const chunk of recording.chunks) { buffer.copyToChannel(chunk, 0, at); at += chunk.length; }
        const source = offline.createBufferSource();
        source.buffer = buffer;
        source.connect(offline.destination);
        source.start();
        const samples = (await offline.startRendering()).getChannelData(0);

        const out = new DataView(new ArrayBuffer(samples.length * 2));
        for (let i = 0; i < samples.length; i++)
            out.setInt16(i * 2, Math.max(-1, Math.min(1, samples[i])) * 32767, true);
        return new Uint8Array(out.buffer);
    }

    function cancel() {
        wanted++;
        if (current) release(current);
        current = null;
    }

    // Ctrl+Shift+M starts and finishes; Esc cancels.
    document.addEventListener('keydown', e => {
        const click = selector => {
            const button = document.querySelector(selector);
            if (!button || button.disabled) return;
            e.preventDefault();
            e.stopPropagation();
            button.click();
        };
        if (e.ctrlKey && e.shiftKey && e.code === 'KeyM') click('.voice-mic');
        else if (e.key === 'Escape') click('.voice-cancel');
    }, true);

    return {
        start, stop, cancel,
        caret: box => box && typeof box.selectionStart === 'number' ? box.selectionStart : 0,
        // After the words are in the box: cursor after them, and the box grown to fit.
        place: (box, caret) => {
            if (!box) return;
            box.focus();
            box.setSelectionRange(caret, caret);
            box.style.height = 'auto';
            box.style.height = box.scrollHeight + 'px';
        }
    };
})();
