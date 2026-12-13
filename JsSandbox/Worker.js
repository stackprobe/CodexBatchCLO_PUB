"use strict";

self.addEventListener("message", async ({ data, ports }) => {
    const send = ports[0].postMessage.bind(ports[0]);
    const encoder = new TextEncoder();
    const encode = encoder.encode.bind(encoder);
    const stringify = JSON.stringify;
    const now = performance.now.bind(performance);
    const isInteger = Number.isInteger;
    const createRecord = Object.create;
    const append = Function.prototype.call.bind(Array.prototype.push);
    const measurements = Object.setPrototypeOf([], null);

    function measure(condition, algorithm, trial, action) {
        if (typeof condition !== "string" || !condition || condition.length > 256 ||
            typeof algorithm !== "string" || !algorithm || algorithm.length > 256 ||
            !isInteger(trial) || trial < 1 || typeof action !== "function" || measurements.length >= 10000) {
            throw new TypeError("measure(condition, algorithm, trial, action) の引数または記録件数が正しくありません。");
        }

        const start = now();
        const value = action();
        const elapsedMilliseconds = now() - start;
        if (value && typeof value.then === "function") {
            throw new TypeError("measure() では同期処理を計測してください。");
        }
        const measurement = createRecord(null);
        measurement.condition = condition;
        measurement.algorithm = algorithm;
        measurement.trial = trial;
        measurement.elapsedMilliseconds = elapsedMilliseconds;
        append(measurements, measurement);
        return value;
    }

    try {
        if (typeof document !== "undefined" || typeof window !== "undefined" || globalThis.chrome?.webview) {
            throw new Error("Worker から DOM またはホスト API が見えています。");
        }

        // 同一オリジン上で実際に配信可能な URL でも、通信 API からは読めないことを確認する。
        let connectBlocked = false;
        try {
            await fetch("Experiment.js", { cache: "no-store" });
        } catch {
            connectBlocked = true;
        }
        if (!connectBlocked) {
            throw new Error("Worker の CSP が通信を拒否していません。");
        }

        for (const name of [
            "fetch", "XMLHttpRequest", "WebSocket", "WebSocketStream", "WebTransport", "EventSource",
            "RTCPeerConnection", "webkitRTCPeerConnection", "importScripts", "Worker", "SharedWorker",
            "indexedDB", "caches", "BroadcastChannel", "FileSystemObserver", "FileSystemHandle",
            "FileSystemFileHandle", "FileSystemDirectoryHandle"
        ]) {
            Object.defineProperty(globalThis, name, { value: undefined, writable: false, configurable: false });
        }
        for (const name of ["storage", "serviceWorker", "locks", "usb", "serial", "hid", "bluetooth"]) {
            Object.defineProperty(navigator, name, { value: undefined, writable: false, configurable: false });
        }
    } catch (error) {
        send({ status: "security-error", message: String(error.message).slice(0, 200) });
        return;
    }

    // The supervisor checks the renderer's job membership after the Worker starts.
    const allowed = new Promise(resolve => {
        ports[0].onmessage = ({ data: token }) => {
            ports[0].onmessage = null;
            resolve(token === "start");
        };
    });
    send({ status: "worker-ready" });
    if (!await allowed) {
        send({ status: "security-error", message: "監督プロセスから実行許可を受け取れませんでした。" });
        return;
    }

    try {
        const experiment = await import("./Experiment.js");
        if (typeof experiment.run !== "function") {
            throw new TypeError("export function run() が必要です。");
        }
        const result = await experiment.run(measure);
        const json = stringify(result);
        if (json === undefined) {
            throw new TypeError("run() は JSON 化できる値を返してください。");
        }
        const measuredJson = stringify(measurements);
        if (encode(json).length + encode(measuredJson).length > data.limit) {
            send({ status: "output-limit", message: "結果が出力サイズ上限を超えました。" });
            return;
        }
        send({ status: "ok", json, measurements: measuredJson });
    } catch (error) {
        send({ status: "javascript-error", message: String(error?.message ?? error).slice(0, 200) });
    }
}, { once: true });
