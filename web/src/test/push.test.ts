import { describe, expect, it } from "vitest";
import { pushSupported, urlBase64ToUint8Array } from "../push";

describe("push helpers", () => {
  it("decodes a base64url VAPID key to bytes", () => {
    // "_-8" في base64url = بايتات 0xff 0xef
    expect(Array.from(urlBase64ToUint8Array("_-8"))).toEqual([0xff, 0xef]);
    expect(Array.from(urlBase64ToUint8Array("AQID"))).toEqual([1, 2, 3]);
  });

  it("reports unsupported where PushManager is missing (jsdom)", () => {
    expect(pushSupported()).toBe(false);
  });
});
