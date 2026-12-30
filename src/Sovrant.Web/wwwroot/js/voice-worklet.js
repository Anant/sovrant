// Hands the microphone's samples to the page. Voice input, see voice.js.
class SovrantCapture extends AudioWorkletProcessor {
    process(inputs) {
        const channel = inputs[0] && inputs[0][0];
        if (channel) this.port.postMessage(channel.slice(0));
        return true;
    }
}
registerProcessor('sovrant-capture', SovrantCapture);
