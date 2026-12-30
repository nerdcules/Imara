# Trial of the download check

December 2026. The rule was built with the 255 projects of the earlier trials, then fixed in place and run on 150 public C# projects it had not seen. They were picked at random from GitHub code searches for `HttpClient` downloads, each under 60 MB. The source was read without its packages, so calls through other libraries were not seen.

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

## Results on the 150 unseen projects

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

Two of the 60 real faults are copies of another one in the list. Counting each once gives 58 of 63.

The test code left out had 5 "unsafe", 2 "safe", 4 "not judged" and 5 "not applicable" methods. An earlier version of this page counted it, and also counted the method that writes first as a real fault.

The methods were read by the same agent that wrote the rule, so nobody has checked the counts independently.
