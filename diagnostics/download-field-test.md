# Trial of the download check

December 2026. The rule was built with the 255 projects of the earlier trials, then fixed in place and run on 150 public C# projects it had not seen. They were picked at random from GitHub code searches for `HttpClient` downloads, each under 60 MB. The source was read without its packages, so calls through other libraries were not seen.

The first trial is described first. The second trial, of the version that follows a download into other methods, is at the end.

## What was measured first

A local server sends the headers and half an answer, then nothing. The client has a time limit of 2 seconds.

| .NET 10 | After 12 seconds |
|---|---|
| `GetAsync`, `GetStringAsync` | ended at 2 s |
| `ResponseHeadersRead`, then any read of the content | still waiting |
| `GetStreamAsync`, then a read | still waiting |
| A token of 2 seconds on `GetAsync`, `GetStreamAsync` or `ReadAsStreamAsync` only | still waiting |
| `CancelPendingRequests` | still waiting |
| A token of 2 seconds on the read, or `WaitAsync` | ended at 2 s |

On .NET Framework 4.8, `Stream.Read` ended at 2 seconds. `CopyToAsync` was still waiting after 330 seconds.

## First trial: 150 unseen projects

Test code is left out, because `check` skips it. "Right" for an unsafe method means that the read can really wait for good and that this is a fault. Every "unsafe" and "safe" method was read.

| Verdict | As first run on unseen code | Right | Rule as it is now, same projects | Right |
|---|---|---|---|---|
| Unsafe | 65 | 60 | 61 | 58 |
| Safe | 18 | 18 | 18 | 18 |
| Not judged | 194 | not read | 198 | not read |
| Not applicable | 18 | not read | 18 | not read |

The first pair of columns is the fair score. The second is not, because the rule was changed after seeing these projects.

The five wrong alarms in the first run:

- Four listen to a stream of events that is meant to stay open.
- One tries to write to the answer first. That fails, so it never reaches the read.

One change was made afterwards: a method that names `text/event-stream` is now "not judged". It moved four methods and nothing else: two of the event streams, and two real faults in an AI chat client that waits for an answer sent as events.

Four of the 60 are in an app that runs in a browser, where a stalled download was not tested.

Two of the 60 real faults are copies of another one in the list. Counting each once gives 58 of 63.

The test code left out had 5 "unsafe", 2 "safe", 4 "not judged" and 5 "not applicable" methods. An earlier version of this page counted it, and also counted the method that writes first as a real fault.

The methods were read by the same agent that wrote the rule, so nobody has checked the counts independently.

## Second trial: following a download into other methods

Imara now reads the methods of the same project that a download is handed to, with the time limit that the call gives them. It does this only where it is certain which method runs. Before the trial, reading the changed verdicts on the earlier projects showed two weaknesses, both fixed first:

- A timer that is switched off with `CancelAfter(Timeout.InfiniteTimeSpan)` counted as a limit.
- A stream class of the project's own, which may set a limit inside, was treated like one of .NET's. This gave a wrong alarm.

The fixed rule then ran on 150 more projects it had not seen, found in the same way. Test code is left out.

| Verdict | Methods | Read | Result |
|---|---|---|---|
| Unsafe, written by hand | 76 | 76 | 67 real faults, 9 in browser apps not tested |
| Unsafe, in one generated file | 99 | a few | the same fault each time |
| Safe | 33 | 33 | 33 right |
| Not judged | 252 | none | |
| Not applicable | 21 | none | |

- No wrong alarm was found among the 76. The nine in browser apps (Blazor WebAssembly) have no limit on the read either, but how a browser treats a stalled download was not tested.
- Four of the 76 are copies of another one in the list.
- The 99 are in one API client written by a tool. After the trial, `check` was changed to leave generated files out and to say how many methods in them can hang. The rule itself was not changed.
- On the same projects, the version before this one gave 11 "safe" verdicts in place of 33. Following settled 26 downloads that were "not judged": 22 safe and 4 unsafe.
- Being careful with a project's own stream classes had a cost: two real faults became "not judged". Their classes limit the size, not the time.
- As before, the agent that wrote the rule also read the results.
