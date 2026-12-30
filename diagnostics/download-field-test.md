# Trial of the download check

December 2026. The rule was built with the 255 projects of the earlier trials, then fixed in place and run on 150 public C# projects it had not seen. They were picked at random from GitHub code searches for `HttpClient` downloads, each under 60 MB. The source was read without its packages, so calls through other libraries were not seen.

Four trials are described, in order. The scores of the first two were corrected after the third, when stalled downloads were measured in a browser: 12 warnings that had been counted as real or as not tested were wrong.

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

Blazor WebAssembly apps run in a browser. This was measured later, in Edge, with 15 seconds of waiting:

| In the browser | .NET 8 | .NET 10 |
|---|---|---|
| `GetStringAsync` | ended at 2 s | ended at 2 s |
| `GetStreamAsync`, then a read | **ended at 2 s** | still waiting |
| `ResponseHeadersRead`, then a read | still waiting | still waiting |
| A token of 2 seconds on the read | ended at 2 s | ended at 2 s |

## First trial: 150 unseen projects

Test code is left out, because `check` skips it. "Right" for an unsafe method means that the read can really wait for good and that this is a fault. Every "unsafe" and "safe" method was read.

| Verdict | As first run on unseen code | Right | Rule as it is now, same projects | Right |
|---|---|---|---|---|
| Unsafe | 65 | 56 | 61 | 54 |
| Safe | 18 | 18 | 18 | 18 |
| Not judged | 194 | not read | 198 | not read |
| Not applicable | 18 | not read | 18 | not read |

The first pair of columns is the fair score. The second is not, because the rule was changed after seeing these projects.

The nine wrong alarms in the first run:

- Four listen to a stream of events that is meant to stay open.
- One tries to write to the answer first. That fails, so it never reaches the read.
- Four are in one browser app on .NET 8 and use `GetStreamAsync`. They were first counted as real faults.

One change was made afterwards: a method that names `text/event-stream` is now "not judged". It moved four methods and nothing else: two of the event streams, and two real faults in an AI chat client that waits for an answer sent as events.

Two of the 56 real faults are copies of another one in the list. Counting each once gives 54 of 63.

The test code left out had 5 "unsafe", 2 "safe", 4 "not judged" and 5 "not applicable" methods. An earlier version of this page counted it, and also counted the method that writes first as a real fault.

The methods were read by the same agent that wrote the rule, so nobody has checked the counts independently.

## Second trial: following a download into other methods

Imara now reads the methods of the same project that a download is handed to, with the time limit that the call gives them. It does this only where it is certain which method runs. Before the trial, reading the changed verdicts on the earlier projects showed two weaknesses, both fixed first:

- A timer that is switched off with `CancelAfter(Timeout.InfiniteTimeSpan)` counted as a limit.
- A stream class of the project's own, which may set a limit inside, was treated like one of .NET's. This gave a wrong alarm.

The fixed rule then ran on 150 more projects it had not seen, found in the same way. Test code is left out.

| Verdict | Methods | Read | Result |
|---|---|---|---|
| Unsafe, written by hand | 76 | 76 | 68 real faults, 8 wrong alarms |
| Unsafe, in one generated file | 99 | a few | the same fault each time |
| Safe | 33 | 33 | 33 right |
| Not judged | 252 | none | |
| Not applicable | 21 | none | |

- The eight wrong alarms are in three browser apps older than .NET 10 and use `GetStreamAsync`. An earlier version of this page said that no wrong alarm was found, because the browser had not been tested.
- Four of the 76 are copies of another one in the list.
- The 99 are in one API client written by a tool. After the trial, `check` was changed to leave generated files out and to say how many methods in them can hang. The rule itself was not changed.
- On the same projects, the version before this one gave 11 "safe" verdicts in place of 33. Following settled 26 downloads that were "not judged": 22 safe and 4 unsafe.
- Being careful with a project's own stream classes had a cost: two real faults became "not judged". Their classes limit the size, not the time.
- As before, the agent that wrote the rule also read the results.

## Third trial: looking at the callers

Three things were changed after the second trial:

- If a method leaves the time limit to its callers, Imara looks at the calls to it in the same project. One call without a limit makes it unsafe. It is safe only if every call sets a limit and no code outside the project can call it.
- `GetStreamAsync` in a browser app older than .NET 10 is no longer reported.
- A project's own stream class is read. If it has nothing to do with time, it is treated like one of .NET's for warnings. This brought back the two lost faults.

The rule was then frozen and run on 150 more projects it had not seen, found in the same way. Test code and generated files are left out. So are two very large libraries that are almost wholly written by a tool; they had 23 warnings, all in generated files.

| Verdict | Methods | Read | Result |
|---|---|---|---|
| Unsafe | 129 | 129 | 124 real faults, 5 wrong alarms |
| Safe | 25 | 25 | 24 right |
| Not judged | 151 | none | |
| Not applicable | 31 | none | |

- Four wrong alarms read a stream that seems meant to stay open. In the fifth, the method replaces the token it is given with one that has a time limit, and the rule missed that.
- The wrong "safe" hands its answer to a method with a read that could not be resolved, because the packages were not there. The rule passed over it in silence.
- The version before this one judged 33 fewer of these downloads: looking at the callers settled 32 as unsafe and 1 as safe.
- 29 of the 129 are in one project.
- The runner reads a whole repository as one project. `check` reads each project on its own, so it sees fewer callers and will judge fewer methods than this.
- The runner treats all code as .NET 10. In a .NET Framework project `check` would say "not judged".

Three things were then fixed: tokens that are replaced, reads that cannot be resolved, and clients whose own limit is switched off and that are read line by line. Seven of the 347 verdicts changed, all to "not judged". Two of the four open streams are still reported. The fourth trial tests this version on new code.

## Fourth trial: several projects in one solution

The runner of the first three trials read a whole repository as one project. That hid a fault: when a download was handed to a method in another project of the solution, `check` crashed. A runner that keeps the projects apart showed it in 17 of the 246 repositories tried. It is fixed.

`check` now also looks for callers in all the projects of the solution. A public method is still never called safe because of its callers, as code outside the solution may call it too.

The version with both changes was frozen and run, with the projects kept apart, on 86 projects it had not seen. No more were left from the search that were small enough. Test code, generated files and .NET Framework projects are left out, as `check` does not judge them. So is one library that is almost wholly written by a tool.

| Verdict | Methods | Read | Result |
|---|---|---|---|
| Unsafe | 86 | 86 | 86 real faults |
| Safe | 13 | 13 | 13 right |
| Not judged | 109 | none | |
| Not applicable | 44 | none | |

- Callers in other projects settled 6 downloads, all unsafe. On 288 projects from the second and third trials they settled 12, all unsafe.
- Callers settled 17 of the 86 in all.
- 42 of the 86 are in two projects, which hold some of the same code more than once.
- Of the 109, 72 leave the time limit to a caller that Imara cannot see or settle. 37 hand the answer to code that it cannot follow.
- The runner does not read the setting that lets one project use another's internal methods, so `check` can find more callers than this. It also does not restore packages.
- The verdicts were checked by reading the source, by the same reader who built the rule. The downloads were not run.
