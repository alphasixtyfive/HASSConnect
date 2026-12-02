const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { test } = require("node:test");
const vm = require("node:vm");

const assets = path.join(__dirname, "../src/HassConnect.App/Assets");
const Hls = require(path.join(assets, "hls.light.min.js"));
const page = fs.readFileSync(path.join(assets, "CameraPlayer.html"), "utf8");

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
  const script = page.match(/<script>([\s\S]+)<\/script>/)[1];
  vm.runInNewContext(script, {
    Hls: TestHls,
    MediaStream: class {},
    document: { querySelector: () => video },
    window: { Hls: TestHls, chrome: { webview }, addEventListener() {} }
  });

  const url = "http://camera.test/api/hls/sample/playlist.m3u8";
  receive({ data: { type: "hls", url } });
  await new Promise(setImmediate);

  assert.deepEqual(messages, ["ready"]);
  assert.equal(media, video);
  assert.equal(source, url);
});
