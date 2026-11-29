import { act, render, screen, waitFor } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { emitLive } from "../liveEvents";
import { useLoad } from "../ui";

function Probe({ live }: { live?: boolean | ("notification" | "booking" | "message")[] }) {
  const r = useLoad(() => fetcher(), [], { live });
  return <div>
    <span data-testid="value">{r.data ?? "none"}</span>
    <span data-testid="loading">{String(r.loading)}</span>
  </div>;
}

let counter = 0;
const fetcher = vi.fn(async () => `v${++counter}`);

describe("useLoad live reload", () => {
  it("reloads silently (no loading flash) when a matching live event arrives", async () => {
    counter = 0; fetcher.mockClear();
    render(<Probe live={["message"]} />);
    await waitFor(() => expect(screen.getByTestId("value")).toHaveTextContent("v1"));
    const seen: string[] = [];
    const obs = new MutationObserver(() => seen.push(screen.getByTestId("loading").textContent ?? ""));
    obs.observe(screen.getByTestId("loading"), { childList: true, characterData: true, subtree: true });

    act(() => emitLive({ type: "message", bookingId: "b1" }));
    await waitFor(() => expect(screen.getByTestId("value")).toHaveTextContent("v2"));
    obs.disconnect();
    expect(seen).not.toContain("true");
  });

  it("ignores event types it did not subscribe to, but always reloads on resync", async () => {
    counter = 0; fetcher.mockClear();
    render(<Probe live={["message"]} />);
    await waitFor(() => expect(fetcher).toHaveBeenCalledTimes(1));
    act(() => emitLive({ type: "notification" }));
    await new Promise(r => setTimeout(r, 450));
    expect(fetcher).toHaveBeenCalledTimes(1);
    act(() => emitLive({ type: "resync" }));
    await waitFor(() => expect(fetcher).toHaveBeenCalledTimes(2));
  });

  it("does nothing on live events when not opted in", async () => {
    counter = 0; fetcher.mockClear();
    render(<Probe />);
    await waitFor(() => expect(fetcher).toHaveBeenCalledTimes(1));
    act(() => emitLive({ type: "booking" }));
    await new Promise(r => setTimeout(r, 450));
    expect(fetcher).toHaveBeenCalledTimes(1);
  });

  it("merges a burst of events into one reload", async () => {
    counter = 0; fetcher.mockClear();
    render(<Probe live />);
    await waitFor(() => expect(fetcher).toHaveBeenCalledTimes(1));
    act(() => { emitLive({ type: "booking" }); emitLive({ type: "notification" }); emitLive({ type: "message" }); });
    await waitFor(() => expect(fetcher).toHaveBeenCalledTimes(2));
    await new Promise(r => setTimeout(r, 450));
    expect(fetcher).toHaveBeenCalledTimes(2);
  });
});
