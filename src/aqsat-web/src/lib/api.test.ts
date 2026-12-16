import { afterEach, describe, expect, it, vi } from "vitest";
import { createRequestId } from "./api";

const UUID_V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

describe("createRequestId", () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("returns a canonical UUID v4 from randomUUID when available", () => {
    expect(createRequestId()).toMatch(UUID_V4);
  });

  it("still returns a real UUID when randomUUID is unavailable (plain-HTTP deployment)", () => {
    // The server binds clientRequestId to a Guid; the old base36 fallback made the whole payment
    // body fail model binding with «درخواست ارسالی نامعتبر است».
    vi.stubGlobal("crypto", {
      getRandomValues: (bytes: Uint8Array) => {
        for (let i = 0; i < bytes.length; i++) {
          bytes[i] = Math.floor(Math.random() * 256);
        }
        return bytes;
      },
    });

    const ids = Array.from({ length: 50 }, () => createRequestId());

    for (const id of ids) {
      expect(id).toMatch(UUID_V4);
    }
    expect(new Set(ids).size).toBe(ids.length);
  });

  it("keeps working when no Web Crypto API exists at all", () => {
    vi.stubGlobal("crypto", undefined);

    expect(createRequestId()).toMatch(UUID_V4);
  });
});
