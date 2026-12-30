# Field test: `imara copies` on AI-built apps

30 December 2026. The apps are public repositories built with AI tools, taken in a fixed order from a list of 155 that was made before the check existed. Most are TypeScript.

## Changes that missed a copy: weak

The rule was frozen by a commit before each trial. Every finding was read in the source.

| Trial | Apps | Findings | Worth raising | Arguable | Wrong |
|---|---|---|---|---|---|
| First, `42fa21e` | 18 | about 9 commits | 2 | | the rest |
| **Second, `9bbaa32`** | **40** | **11** | **3** | **3** | **5** |

In the second trial, 1 of the 40 apps could not be checked: its clone holds no files. One commit was listed twice and is counted once.

**Worth raising, all minor**

- Rezeptmeister: deleting a recipe got error handling; deleting a note did not.
- upspace: updating a price rule now waits until the lists are refreshed; creating, switching and deleting one do not.
- moneytalks: the script that checks the chatbot's guards has its own copy of the clean-up function, which lacks a later fix. So it tests old code.

**Arguable**

- helpdesk-flow-verse: the sign-up page does not wait for the session check that the login page waits for.
- geometry-node: one of two join nodes accepts a second input name.
- ju-s-miami-trip: the admin login keeps its button disabled if signing in throws, which it rarely does.

**Wrong**

- arthurs-blog: the other function does not change the value that is saved for undoing.
- claude-suite: the other function already leaves out missing numbers.
- PrismAi, two: an admin is meant to open unpublished templates; the delete function never gives the error that is now handled.
- desk.md: the button is already disabled at that moment.

So these findings are shown second, worded as a question, and never fail a build.

## How often is a change forgotten in the other copy?

Rarely, as far as history can show. In the same 40 apps, about 7,400 edits changed how a function that has a copy behaves:

| What happened | Edits | Share |
|---|---|---|
| Same edit in both copies, same commit | 1,793 | 24% |
| Same edit reached the other copy in a later commit | 36 | 0.5% |
| Never made in the other copy | 5,547 | 75% |

Only word-for-word equal edits count as the same, and copies here include functions that are only half alike, so the true number of late ones is higher. Most of the 36 were planned steps or design work. One was plainly a forgotten repair: curators fixed how links are shown in one chat component and then, the same day, in its copy.

**The cost that shows is making the same edit twice, not forgetting it.**

## Functions that exist more than once: dependable

In 35 of the 39 apps that could be checked there were 536 groups of nearly equal functions, about 21,000 extra lines. In 25 apps at least one commit had to edit several functions of a group. A random 20 groups were looked at by name, place and size, not line by line: nearly all were plainly the same job written again.

Speed: 4 seconds for a typical app, 22 for the slowest, with five running at once.

## Not known

- Whether an owner would pay to have the copies merged, or finds the map useful. Nobody has been asked.
- How good `--changed` is on real work in progress. It has only been tested on small made-up repositories.
- Whether copy finders that exist already, such as jscpd, find the same groups. They have not been compared.
