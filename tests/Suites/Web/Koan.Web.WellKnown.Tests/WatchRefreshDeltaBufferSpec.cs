using Koan.Testing.Integration;

namespace Koan.Web.WellKnown.Tests;

/// <summary>
/// WEB-0095 (v2.1 review tidy): every <c>refresh()</c> of the generated watch() store starts its own delta buffer. A delta
/// that arrived while an earlier, overlapped refresh was in flight is already reflected in the newer refresh's GET, so it
/// must not be replayed over that GET's result: replaying it would put a row back to a value the server has moved past.
/// <para>Revert: in <c>KoanClientSurfaceBuilder</c>'s emitted <c>refresh()</c>, restore
/// <c>if (!pendingDeltas) pendingDeltas = [];</c>; the newer refresh then inherits the superseded one's buffer and
/// publishes <c>A-old</c>.</para>
/// </summary>
public sealed class WatchRefreshDeltaBufferSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_refresh_does_not_replay_deltas_buffered_by_the_refresh_it_superseded()
    {
        var node = NodeScript.Locate();
        Assert.SkipUnless(node is not null, "Node.js is not on PATH; the generated client.mjs watch() semantics need a JavaScript runtime to execute.");

        await using var host = await KoanWebTestHost.Start(environment: "Development", ct: Ct);
        var script = await host.Client.GetStringAsync("/_koan/client.mjs", Ct);

        var directory = Path.Combine(Path.GetTempPath(), $"koan-watch-buffer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(Path.Combine(directory, "client.mjs"), script, utf8, Ct);
            await File.WriteAllTextAsync(Path.Combine(directory, "driver.mjs"), DriverScript, utf8, Ct);

            var run = await NodeScript.Run(node!, directory, "driver.mjs", TimeSpan.FromSeconds(60), Ct);

            var output = $"{Environment.NewLine}stdout:{Environment.NewLine}{run.StdOut}{Environment.NewLine}stderr:{Environment.NewLine}{run.StdErr}";
            run.TimedOut.Should().BeFalse($"the watch() buffer driver should finish within the timeout.{output}");
            run.ExitCode.Should().Be(0, $"a refresh should buffer only the deltas that follow its own GET.{output}");
            run.StdOut.Should().Contain("watch-buffer: ok");
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: a lingering temp directory does not affect the verdict.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort.
            }
        }
    }

    private const string DriverScript = """
import { createKoanClient } from "./client.mjs";

const check = (condition, message) => {
  if (!condition) throw new Error(`watch() refresh buffer violated: ${message}`);
};
const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
const settle = async () => { for (let i = 0; i < 5; i++) await flush(); };
const titleOf = (snapshot, id) => snapshot.items.find((item) => item.id === id)?.title;
const okResponse = (body) => ({ ok: true, status: 200, statusText: "OK", text: async () => JSON.stringify(body), headers: { get: () => null } });

// Every GET is parked until the driver answers it, so two refreshes can be held in flight deterministically.
const held = [];
async function fakeFetch(url, init) {
  return new Promise((resolve) => held.push({ respond: (body) => resolve(okResponse(body)) }));
}
const waitForHeld = async (count) => {
  for (let i = 0; i < 50 && held.length < count; i++) await flush();
  check(held.length === count, `expected ${count} in-flight request(s) (saw ${held.length})`);
};

class FakeEventSource {
  static instances = [];
  constructor(url, init) {
    this.closed = false;
    this.listeners = {};
    FakeEventSource.instances.push(this);
  }
  addEventListener(type, handler) {
    (this.listeners[type] ??= []).push(handler);
  }
  removeEventListener(type, handler) {
    this.listeners[type] = (this.listeners[type] ?? []).filter((h) => h !== handler);
  }
  close() {
    this.closed = true;
  }
  emit(type, payload) {
    const evt = payload === undefined ? { type } : { type, data: JSON.stringify(payload) };
    for (const handler of [...(this.listeners[type] ?? [])]) handler(evt);
  }
}
globalThis.EventSource = FakeEventSource;

const client = createKoanClient({ baseUrl: "http://x", fetch: fakeFetch });
const store = client.liveTodos.watch();
const unsubscribe = store.subscribe(() => {});

// Refresh A (the initial load) is in flight when a delta arrives; A buffers it.
await waitForHeld(1);
const source = FakeEventSource.instances[FakeEventSource.instances.length - 1];
source.emit("open");
source.emit("upserted", { key: "a", data: { id: "a", title: "A-old" } });

// Refresh B is issued after that delta, so its GET already reflects it, and the server has since moved on.
const explicit = store.refresh();
await waitForHeld(2);
const [superseded, live] = held.splice(0, 2);
superseded.respond([{ id: "a", title: "A-old" }]);
await settle();
live.respond([{ id: "a", title: "A-new" }]);
const items = await explicit;

check(titleOf(store.getSnapshot(), "a") === "A-new",
  `the newer refresh publishes its own GET, not a delta its superseded predecessor buffered (saw ${titleOf(store.getSnapshot(), "a")})`);
check(items === store.getSnapshot().items, "refresh() resolves the published items");
check(held.length === 0, "no request was left in flight");

unsubscribe();
store.close();
console.log("watch-buffer: ok");
""";
}
