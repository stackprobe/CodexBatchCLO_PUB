"use strict";

const bridge = chrome.webview;
bridge.addEventListener("message", ({ data: configuration }) => {
    let worker;
    let timer;
    let finished = false;

    function finish(response) {
        if (finished) {
            return;
        }
        finished = true;
        clearTimeout(timer);
        worker?.terminate();
        bridge.postMessage(response);
    }

    try {
        worker = new Worker("Worker.js", { type: "module" });
        const channel = new MessageChannel();
        channel.port1.onmessage = ({ data }) => {
            if (data.status === "worker-ready") {
                bridge.addEventListener("message", () => channel.port1.postMessage("start"), { once: true });
                bridge.postMessage({ status: "worker-ready" });
                return;
            }
            if (data.status !== "ok") {
                finish({ status: data.status, message: data.message });
                return;
            }
            try {
                finish({ status: "ok", result: JSON.parse(data.json), measurements: JSON.parse(data.measurements) });
            } catch {
                finish({ status: "javascript-error", message: "結果を JSON として解釈できませんでした。" });
            }
        };
        worker.onerror = () => finish({ status: "security-error", message: "専用 Worker を起動できませんでした。" });
        timer = setTimeout(() => finish({ status: "timeout", message: "Worker の実行時間上限に達しました。" }),
            configuration.timeout);
        worker.postMessage({ limit: configuration.limit }, [channel.port2]);
    } catch {
        finish({ status: "security-error", message: "Worker の分離を設定できませんでした。" });
    }
}, { once: true });

bridge.postMessage({ status: "ready" });
