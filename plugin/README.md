# The Imara skill for Claude Code

AI assistants repair one copy of a function and miss the others. This skill has Claude Code check for that by itself, with the `imara` program, before it says that it is done.

![You ask for a change; Claude edits a function and runs "imara copies --changed". Exit code 0: it tells you. 1: it reads both functions, repairs the copy or says why it differs, and checks again. 2: it says what could not be checked](how-it-works.svg)

## Install

First install the [`imara` program](https://github.com/nerdcules/Imara#install). Then type these in Claude Code, one at a time:

```
/plugin marketplace add nerdcules/Imara
/plugin install imara@imara
```

You don't have to call the skill. Claude reads its description, and starts it when the work fits. You can also ask: *"use imara to check this"*.

To get a newer version, run `claude plugin marketplace update imara` and then `claude plugin update imara@imara` in a terminal, and restart Claude Code.

## What it does in which language

| | C# | TypeScript | JavaScript | Python |
|---|:-:|:-:|:-:|:-:|
| A copy that missed your change | ✓ | ✓ | ✓ | ✓ |
| Functions that exist more than once | ✓ | ✓ | ✓ | ✓ |
| Methods that can hang | ✓ | – | – | – |

## Scenarios

The projects are made up. What Imara says in them is its real output, some of it shortened.

### 1. A repair that has to go in two places

> **You:** Prices of 0 are mistakes in the UK feed. Skip them.

Claude changes `read_prices` in `uk/feeds/prices.py`. The skill then runs `imara copies . --changed`:

```text
CHANGES THAT MAY HAVE MISSED A COPY: 1
A similar function still has the old code. Should it change too?

since HEAD
  changed:   uk/feeds/prices.py:4  read_prices
  not here:  us/feeds/prices.py:4  read_prices
    + or row["price"]=="0"
```

You asked about the UK only, so Claude leaves the US file alone and tells you: *the same function in `us/feeds/prices.py` still accepts a price of 0. Should it change too?* Had you asked for "the price feeds", it would have repaired both and checked again.

### 2. Three totals, one bug

> **You:** Lines with a negative price must not count towards a total.

Claude finds `CartTotal`. Imara names the two it would have missed:

```text
  changed:   Cart/CartTotals.cs:10  CartTotal
  not here:  Admin/Invoices.cs:10  InvoiceTotal
  not here:  Checkout/OrderSummary.cs:10  OrderTotal
```

The rule holds for every total, so Claude repairs all three, and runs the check until it ends with 0.

### 3. "Clean up the duplicated code"

> **You:** This app was built quickly. What is duplicated in it?

`imara copies .` lists the groups, those most worth merging first:

```text
4 copies, the same code, 33 extra lines
  src/app/invoices/invoices-table.ts:2  sortInvoices
  src/app/orders/orders-table.ts:2  sortOrders
  src/app/products/products-table.ts:2  sortProducts
  src/app/products/products-table.ts:14  sortVariants
  Advice: Export one function from a shared file and import it in the others.
```

Claude shows you the list. It merges only when you ask, one group at a time, and runs your tests after each.

### 4. "Why does this hang?" (C# only)

> **You:** The thumbnail job sometimes never ends.

`imara check Shop.slnx` loads the solution:

```text
Media/Thumbnails.cs:9  Thumbnails.Resize
  - Nothing limits how long it waits, so a stuck program blocks it for good.
  - It captures error output but never reads it, so a program that prints a lot blocks both sides.

These methods already do it safely. Reuse one instead of writing another:
  Media/Thumbnails.cs:18  Thumbnails.Version
```

Claude rewrites `Resize` in the way `Version` already works. This check loads the project with MSBuild, which can run code from it, so the skill uses it only on code that you already build or trust.

### 5. A folder that was copied whole

`portal-us` began as a copy of `portal`, and both live on. Imara says so with each copy: *"These files have the same path in portal-us and portal, so one folder may be a copy of the other."* If they are meant to stay separate, Claude does not merge them. After each change to one, it tells you which functions in the other still have the old code.

### 6. The extension is slow, or skipped a project

> **You:** *(pastes a report from **Imara: Create Diagnostic Report**)* What is wrong here?

Claude explains each cause in it, which part of a scan takes long, and what to set. The report holds no code and no names, so it asks you which project "solution 2" is.

## What it does not do

- It never installs anything, changes git's settings or sends a report without asking you.
- It does not merge copies that you did not ask about.
- "Nothing found" is not proof. An edit that changes only a number or a text is not reported, and a new file counts after `git add`.

The whole skill is one file that you can read: [SKILL.md](skills/imara/SKILL.md).
