const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { test } = require("node:test");
const vm = require("node:vm");

const assets = path.join(__dirname, "../src/HassConnect.App/Assets");
const Hls = require(path.join(assets, "hls.light.min.js"));
const page = fs.readFileSync(path.join(assets, "CameraPlayer.html"), "utf8");
const script = page.match(/<script>([\s\S]+)<\/script>/)[1];

test("the camera page starts its bundled HLS player", async () => {
  let receive;
  let media;
  let source;
  const messages = [];
  const video = { addEventListener() {}, requestVideoFrameCallback() {} };

  class TestHls extends Hls {
    static isSupported() { return true; }
    attachMedia(element) { media = element; }
    loadSource(url) { source = url; }
  }

  const webview = {
    addEventListener(name, handler) {
      assert.equal(name, "message");
      receive = handler;
    },
    postMessage(message) { messages.push(message.type); }
  };
  vm.runInNewContext(script, {
    Hls: TestHls,
    document: { querySelector: () => video, addEventListener() {} },
    window: { Hls: TestHls, chrome: { webview }, addEventListener() {} }
  });

  const url = "http://camera.test/api/hls/sample/playlist.m3u8";
  receive({ data: { type: "hls", url } });
  await new Promise(setImmediate);

  assert.deepEqual(messages, ["ready"]);
  assert.equal(media, video);
  assert.equal(source, url);
});

test("the camera page times a frozen picture only while visible", () => {
  let frame;
  let visibilityChanged;
  let scheduled;
  let now = 0;
  const messages = [];
  const video = {
    addEventListener() {},
    requestVideoFrameCallback(callback) { frame = callback; }
  };
  const document = {
    hidden: false,
    querySelector: () => video,
    addEventListener(name, callback) {
      assert.equal(name, "visibilitychange");
      visibilityChanged = callback;
    }
  };
  vm.runInNewContext(script, {
    document,
    performance: { now: () => now },
    setTimeout: (callback, delay) => scheduled = { callback, due: now + delay },
    clearTimeout(timer) { if (timer === scheduled) scheduled = undefined; },
    window: {
      addEventListener() {},
      chrome: { webview: {
        addEventListener() {},
        postMessage(message) { messages.push(message.type); }
      } }
    }
  });

  function advanceTo(timestamp) {
    now = timestamp;
    if (scheduled?.due <= now) {
      const { callback } = scheduled;
      scheduled = undefined;
      callback();
    }
  }

  assert.deepEqual(messages, ["ready"]);
  assert.equal(scheduled, undefined);
  frame(now);
  assert.deepEqual(messages, ["ready", "playing"]);
  advanceTo(9_000);
  frame(now);
  advanceTo(10_000);
  assert.deepEqual(messages, ["ready", "playing"]);

  document.hidden = true;
  visibilityChanged();
  advanceTo(40_000);
  assert.deepEqual(messages, ["ready", "playing"]);
  document.hidden = false;
  visibilityChanged();
  advanceTo(49_999);
  assert.deepEqual(messages, ["ready", "playing"]);
  advanceTo(50_000);
  assert.deepEqual(messages, ["ready", "playing", "failed"]);
});
