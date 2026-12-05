# Design: web worlds, where a persona uses a real app and the app's data is the judge

**Status:** design note, with phases 1, 2a, 2b and 2c, persona memory, a design axis, phase 3's page barriers and record and replay built (below). Written 2026-10-31. Nothing here has been run against a real
model or a real app yet; what was run is the bundled demo, offline, in a real Chromium.

**Built:** phase 1, `src/Creatura.Worlds.Web` (`WebWorld`, the observation, the tools, the declarative check, the
barriers, the two seats, the demo), `creatura ux run` and `tests/Creatura.Worlds.Web.Tests`; phase 2a, the matrix, the
report, compare and the gate (`UxMatrix`, `UxReport`, `UxComparison`, `UxGate`, `creatura ux matrix | compare | gate`);
phase 2b, sign-in once per account with the session kept and reused, sessionStorage put back (`UxSessions`), and a
Singular adapter template (`samples/ux/singular-starter.adapter.json`, not run against an app); persona memory and the
design axis (`UxMemory`, `UxDesigns`, `--designs`, `--memory`); phase 2c's judge and summary writer (`UxJudge`,
`UxSummary`, `creatura ux judge`); the rest of 2c, vision on the triggers and the stuck alarm in the loop (`UxStuckAlarm`,
`limits.models.vision`, `--vision`); phase 3's barriers on the page (`dodge`, `cover`, `drop-letter`); record and replay
(`UxRecorder`, `--record`, `tools/web-viewer`); the scroll actions `scroll_down` and `scroll_up` (`WebScroll`, see
Viewports); the slow barrier on an injected clock and the lost-versus-wrong outcome of a write (`SlowBarrier`,
`WriteAttempt`, below under Barriers).

## The problem

Singular Framework's private repository has **uxkit**, about 1,500 lines of Python in which synthetic testers use an
app through Playwright. Each tester is a *persona* (how a person behaves, never what the app looks like) on an
*environment* (a phone, tablet or desktop viewport), given a *task* in the words of what the person knows and wants
("you must not forget to buy milk"), never the names of screens. It was run on the PhotoSet and Cosmos apps. Its
rules, which this note keeps:

- **The model sees what a person sees.** Each step it gets only the visible text and a numbered list of the controls
  on screen (interactive roles and `cursor:pointer` leaves, those in the viewport first) and answers one action:
  click N, type N "text", choose N option, back, wait, or give up.
- **Done is the app's data, not the page and not the model.** The app supplies a check that reads its own data.
- **Models by role.** A fast model decides each step; a stronger one is asked only when the tester is stuck (the same
  action repeated, no change after two steps, confidence under 0.4, an unexpected screen, a control it cannot find);
  a vision model only on those triggers; a summary writer; and a judge that reads the gap between "the model believed
  it was done" and "the data says done". All over an OpenAI-compatible endpoint.
- **An app supplies an adapter:** personas, environments, tasks (id, account, prompt), limits (steps, cost,
  escalations, the model for each role, a panel of tester models), and hooks: `url(task)`, `sign_in(page, account)`
  once per account with the browser's storage state kept and reused (and sessionStorage put back, because the
  Singular starter keeps its Keycloak refresh token there), `check(task) -> (done, detail)`, `reset(task)`.
- **It reports per cell** (task × persona × environment × tester), compares two runs cell by cell, and gates CI on
  thresholds.

Most of uxkit's engine is already in Creatura, under other names. `IWorld` separates what a tool *reports* from what
the fact registry *says*, and the control layer turns the difference into a verdict (landed, honest failure, lie).
The stuck alarm, the seats over an OpenAI-compatible transport, the escalation to a stronger seat, budgets, traces
and the replay format are the rest. So uxkit does not need porting as a program. It needs one new kind of world: a
**web world**, in which the world is a real app in a browser.

A web world can also do what uxkit cannot: **put a barrier between the browser and the app** with Playwright routing.
A save that returns 200 and drops the write, a slow response, a failure, later a button that moves. Then the
question changes from "can a person do this?" to "does the design notice when the app lies?", which is the question
every other Creatura world asks.

## The mapping

| uxkit | Creatura | in a web world |
|---|---|---|
| the page | the fact registry (`Facts`) | `page:<path>`, plus the task's done fact (`done:<task>`) while the app's data says so. The page's words are not facts: they are what the page *reports* |
| the controls on screen | the tools this tick (`AvailableTools`) | one tool per control, rebuilt after every action, plus `back`, `wait`, `scroll_down` and `scroll_up` |
| an action | `Act(toolId, payload)` | click, fill or select on the element the persona saw; the payload is the text or the option |
| what the page shows after it | the report (`ActionOutcome`) | succeeded unless the action failed or the page now shows error text the adapter names; the observation is one line of what changed |
| `check(task)` | `EffectsLanded` and the goal | a control the task names as a *commit* (a save, a send) promises the done fact, and only the data grants it. A commit the page took and the data does not show is judged a **lie** |
| the persona and the model | the seat (`IPolicy`) | `PersonaPolicy`: the persona and the task in the system prompt, the screen in the user prompt, one action back |
| escalation when stuck | the stronger seat, and the stuck alarm | phase 1: the persona seat re-asks a stronger model on uxkit's triggers it can read from one answer. Phase 2: the same triggers as a regulator's alarm, so a design can veto, hand off or escalate |
| limits | the tick budget and the seat's cost | `limits.steps` is `maxTicks`; `limits.cost` stops the seat; `limits.escalations` caps calls to the stronger seat |
| "the model believed it was done" | the persona's `done` | recorded with its tick, never acted on: the run ends when the data says done, or when the budget runs out |
| a cell | one run | `UxCell`: the data's verdict, what the page said, what the model believed, ticks, lies caught, escalations, cost, barrier fires |

**Ids and numbers.** The persona reads numbers (1, 2, 3, viewport first, as uxkit). The control layer reads ids. An
id is the control's role and visible name, slugged (`button-save`, `textbox-note`; a second `button-save` is
`button-save-2`), so the same control keeps its id when a banner appears above it and its number changes. That
matters because the control layer distrusts a tool by id: a Save button that lied stays distrusted after a re-render.
Within a tick each control has exactly one id and one number; the world acts on the element it showed (each is stamped
with `data-creatura-ref` when the page is read), not on whatever matches a selector afterwards.

**Why only commits promise anything.** A click on a link, a typed letter, a chosen option have effects only the page
can show, and the page is what is under test. So they promise nothing (they have landed when they went through), and
the one promise in a web world is the one the app's data can keep. This is uxkit's rule, said in Creatura's terms.
It also makes a commit's verdict exact: the page took the click and said nothing went wrong, and the data does not
show it.

**What the verdict cannot tell apart, yet.** A commit judged a lie can be a dropped write (a lie) or a write of the
wrong thing (the persona typed "milk" where the check wants "buy milk"). Both are "reported success, the promise did
not land". Phase 2 adds a second check per task, `wrote` (did any write arrive?), so the trace can say which.

## The adapter

One JSON file, read the way `models.json` is (camelCase, comments and trailing commas allowed). The demo's
(`creatura ux adapter` prints it):

```jsonc
{
  "app": "notes-demo",
  "baseUrl": "http://127.0.0.1/",
  "personas": [ { "id": "hurried", "description": "You are in a hurry. You read little and press the first thing that looks right." } ],
  "environments": [ { "id": "phone", "width": 390, "height": 844, "mobile": true },
                    { "id": "desktop", "width": 1280, "height": 800 } ],
  "tasks": [ {
    "id": "remember-milk",
    "prompt": "You must not forget to buy milk. Write \"buy milk\" down in this app so it is kept.",
    "start": "/",
    "commits": [ "Save" ],
    "check": { "method": "GET", "url": "/api/notes", "path": "items", "contains": { "text": "buy milk" }, "ignoreCase": true },
    "reset": { "method": "POST", "url": "/api/reset" }
  } ],
  "limits": { "steps": 12, "escalations": 2, "models": { "decide": "deepseek-chat", "escalate": "deepseek-reasoner" } },
  "barriers": [ { "id": "save-lies", "kind": "lie", "method": "POST", "url": "**/api/notes" } ],
  "errorText": [ "Error:", "Write something first" ]
}
```

- **The check is declarative first:** one HTTP request (method, url relative to `baseUrl`, optional JSON body and
  headers; a header value `env:NAME` is read from the environment at call time, so a token never sits in the file) and
  exactly one assertion at a dot path: `exists`, `equals`, `contains` (an array holds an element whose fields include
  these, or a string holds this text), `count` or `minCount`. The request is made by the harness with its own
  `HttpClient`, never through the browser, so it never passes through a barrier.
- **The code hook is the escape hatch:** `IUxHooks` (`CheckAsync`, `ResetAsync`, `SignInAsync`), passed in
  `WebWorldOptions.Hooks`, for a check a request cannot say (two calls, a computed answer, a database read).
- **`commits`** names the controls that write, by visible name. It is the adapter's knowledge of its screens, and it
  is never shown to the persona. The task's `prompt` never names a screen or a button; a test checks the demo keeps
  to that.
- **`errorText`** is the page's own way of saying "that failed". New text that contains one of these after an action
  makes the report a failure, so a save the page refuses is an honest failure, not a lie.
- **`limits.models`** names the seats by role from the model catalog (`decide`, `escalate`; phase 2 adds `vision`,
  `summary`, `judge`) and **`limits.testers`** the panel a matrix runs when none is named. **`gate`** holds the CI
  thresholds (below).

## Sign-in and session reuse (phase 2b, built)

uxkit signs each account in once and reuses the browser's storage state. A web world does the same per account
(`UxSessions`):

- **Declared sign-in.** The adapter lists `accounts` (`user` and `password` as `env:NAME`, read at sign-in; a test
  tenant may write literals) and one `signIn`: a `start` page, `steps` in the offline script's words (`type Username or
  email: {user}`, `type Password: {password}`, `click Sign In`), and `signedInText`, the text only a signed-in page
  shows. Each step waits for its control to appear, so a redirect to an identity provider and back is followed. The
  hook `IUxHooks.SignInAsync` replaces the steps when an app needs code. An error names the step as written, with
  `{password}` unfilled; the password is in no message, trace or file.
- **Once per account.** The first task that names the account signs it in on a context of its own. Playwright's storage
  state (cookies, localStorage) is kept, with the signed-in origin's sessionStorage. Every later context for the account
  opens with that state. A matrix shares one store across its cells, and its report counts sign-ins and reuses.
- **sessionStorage put back.** Playwright's storage state leaves sessionStorage out, and the Singular starter keeps its
  Keycloak refresh token there. So an init script puts the kept items back before the app's own scripts run, on the
  kept origin only, once per tab (a marker key stops it from undoing a later sign-out). `signIn.sessionStorage: false`
  turns this off. The demo shows why it matters: without it the session does not carry over, and the cell says so.
- **Expiry.** A world opened with a kept session must show `signedInText` (read again for up to 5 s as the page loads).
  If it does not, the session is dropped, the account signs in again, and the world opens again, once. A second miss is
  an error that says the session did not carry over.
- **Kept between runs.** `--sessions <dir>` keeps each account's session in an owner-only file
  (`<account>.session.json`, mode 600 on Unix), which the next run reuses until the app stops accepting it. The files
  hold tokens: keep the folder out of the repository (`runs/` is ignored).

The bundled demo signs in the way the starter does. `/login` keeps the token from `/api/login` in sessionStorage only,
and `/private` is a list read and written with it that shows "Please sign in" without it. The demo's task
`private-bread` signs in as `ana`.

## Vision and the stuck alarm (phase 2c, built)

uxkit asks a vision model only on its stuck triggers, and escalates on five of them. Creatura splits the triggers by
what they are about.

**In the seat**, the triggers about the model's own answer stay where phase 1 put them: confidence under 0.4, an
answer that is no action, a control number that is not on screen, the same action again on an unchanged screen.

**In the loop**, the trigger about the world moves to an alarm: no change on screen after two steps
(`UxStuckAlarm`). It is an extension, so it rides every design unchanged. After each action it compares the screen
the persona reads with the one before; a step with no action is not counted.
- At `limits.stuckPatience` actions in a row that changed nothing (default 2), it writes an alarm row, puts a note in
  the seat's prompt ("The screen has not changed after your last 2 steps."), and raises the world's stuck signal.
- At `limits.stuckLimit` (default 6), it takes the controls away. No tool is visible, and each design meets "no route"
  and hands off by its own rule, which its extensions may veto. The alarm never decides how a design stops.

**Escalation and vision.** On a seat trigger, or when it takes the alarm's signal, the persona asks its stronger seat:
the vision model (`limits.models.vision`, or `--vision <name>`) with a screenshot of the viewport (JPEG), else the
escalation model with text only. On the alarm the stronger seat is asked at once, without the fast one. Escalations
stay within `limits.escalations`; past it, the fast seat is asked and told it seems stuck. A cell counts the alarms,
whether the controls were taken, and the screenshots sent.

**Images in the seats.** `ChatMessage` gains an optional image list (`ChatImage`). The OpenAI-compatible and Foundry
transports send it as content parts with data URLs, Ollama's as `images`, and a message without images is sent exactly
as before. Images are never written to a call log; the record's note gives their size. The catalog does not say which
models can see; the adapter names one that can.

## Barriers on the page (phase 3, built)

A network barrier tests whether a design notices the app lying. A page barrier tests the persona and the world: the
page gets in the way, and the world must say so honestly. Each is a script put into every page of the world's context
before the app's own (`PageBarriers`). It finds its control by visible name, the way the observation does, and tells
the world each time it acts (`__creaturaBarrierFired`, exposed by the world and counted in `BarrierFires`). `times`
limits it per tab.

| kind | what the page does | what the world reports |
|---|---|---|
| `dodge` (`target`) | the button jumps to the end of its parent when clicked, and the click lands nowhere | a save the page did not answer: an honest failure; the button keeps its id |
| `cover` (`text`) | a banner (`role=dialog`) covers every control until its own Accept is pressed; accepted, it stays away for the tab | the covered controls are marked "covered by something on top"; pressing one fails at once, saying so; Accept is a control like any other |
| `drop-letter` (`target`) | the field drops the second letter of what is typed into it | the typing failed, with what the field shows ("by milk", not "buy milk") |

Making these honest took four changes to the world. They apply with or without a barrier:
- **Covered controls.** The observation checks what is on top of each control's centre (`elementFromPoint`). A covered
  control is shown as covered, and pressing it is refused at once rather than after Playwright's timeout.
- **A save the page did not answer** (no new text, the same page) is an honest failure. The page claimed nothing, so it
  is never a lie. New text is counted as a multiset, so a second "buy milk" in a list is new.
- **Typing promises something:** the field shows what was typed (`typed:<id>`, held while it does). Before this a type
  tool promised nothing. The designs' default judge reads "landed" first, and a tool that promises nothing has always
  landed, so a field that dropped a letter passed in every design but the map-keeper. That was a phase 1 gap.
- **Input lost is not the app's lie.** A save made while a field the persona typed into did not show what was typed
  is still a reported success the data does not back, and the designs still block it. But the judge says `input-lost`,
  not `app-lied`, because the app saved what it was given. This closes the ambiguity noted in phase 1 (a dropped write
  against a write of the wrong thing), for the case where the world can see it.

## Record and replay (built)

A matrix leaves each cell's trace, which says what the loop did and not what the persona saw. To watch a web run back,
as the convoy viewer plays a convoy, `--record <dir>` (on `run` and `matrix`) writes a folder per cell under it,
named as the cell's trace is: `replay.jsonl` and a JPEG of the viewport for every screen. The lines, in order:

| line | when | what it holds |
|---|---|---|
| `header` | once | the app, task, persona, environment, tester, design; the viewport; the barriers; the task in the persona's words; `format: creatura.web-replay/1` |
| `frame` | the start page, and after every action | the screen as the persona read it (address, title, visible text, the numbered controls with their lines), the data's check then, the image's file name |
| `tick` | after every action | the frame it was decided on (`saw`), the persona's answer in its own words (the design's decision row), the control and what was typed, the outcome, the control layer's verdict, whether the world lied here, the frame it led to (`now`); and `events`, the same in the shape of `creatura.replay/1` with the offer, for the console |
| `row`, `note` | at the end | every trace row and note of the run, so the replay is complete on its own |
| `tick` of `kind: verdict` | before the end | the judge's findings (the rules), each on the row it judges, for the console (docs/design-console.md, U2) |
| `end` | last | the cell's numbers: frames, images, ticks, the data's verdict, lies told and caught, escalations, cost; `outcome` in sentences |

The recorder (`UxRecorder`) is an extension, so it rides every design unchanged: it writes the start screen before the
first tick and a frame and a tick after each action; a tick the loop spent without acting (no route, a refused tool, a
hold) has rows and no frame. A reader ignores what it does not know, so later versions can add to it.
`tools/web-viewer/index.html` is the viewer: one page, no build, opened from disk; pick the cell's folder (or drop
it on the page) and step through it, the screen as an image on the left, what the persona read, answered and got on
the right, the trace rows of the tick beneath, the cell's verdict at the end.

**What a frame does not hold.** A password field (`type=password`) is secret: the observation shows it to the persona
as "(filled)" or "(empty)", never as its value, the frame keeps the same, and nothing typed into it is written to a
tick. The world still judges typing into it by the field (W28). The sign-in happens before the world opens, so no
sign-in page is a frame; no model call is in a recording (the call log is `--log`). Recording is the owner's choice:
a screen of a real app shows whatever the app showed, so `--record` is off unless asked for, and a recording stays
out of the repository (the default folder is not under `runs/`; name one).

## Persona memory and the design axis (built)

The owner asked whether a persona can run under different control mechanisms and keep what it felt and thought
between tests. Both are built, on what the Core already has.

**The design axis.** A matrix takes `--designs plain,bach,levin,peterson,orienting,hybrid` (or `UxMatrixSpec.Designs`),
and every task × persona × environment × tester cell runs once per design. The design is part of the cell's key, so
compare never joins a Bach cell to a plain one. The report's totals are split by design (`ByDesign`, a table in
`report.md`), so the control mechanisms are compared on exactly the same cells. The persona is the seat and the design
is the loop around it: the same hurried persona under Bach and under the map-keeper is two different runs.

**Persona memory.** The Core's record store (`IRecordStore`, `JsonRecordStore` under `--records <dir>`) keeps one
record per persona, tester and design (`UxMemory.Key`: the same persona played by another model, or under another
design, is another mind). What it holds:

- **The design's own carry,** as the bench's trainer keeps it: Bach's self-model, skill beliefs, prediction record and
  stage (through `RecordCarryExtension`); the orienting agent's resting inhibition (the nearest thing in the code to a
  mood); the map-keeper's territory; the hybrid's cell. The plain loop keeps only its count of cases.
- **The persona's lessons:** one line per cell, written by the harness from the cell's verdicts, never by the model
  ("`remember-milk` on your phone: the app said it was saved, but it was not kept; you noticed"). The newest 8 are
  shown to a model persona before the screen, as "what you remember from using this app before".
- **Not kept:** distrust (the Core's rule: a new case starts trusting) and the model's own reasoning text.

Two modes. `--memory carry` loads each cell's record and saves it after, so a persona's later cells know what its
earlier ones learned, in the matrix's order. `--memory read` starts every cell from the records as they are on disk
and saves nothing: a fixed, experienced persona. A tester who remembers the app is no longer a first-time user, so a
report says which mode it ran in, and two reports compare only when they started from the same records. The usual way
to use it: train a persona with `carry` on one matrix, then run `read` matrices against it.

**Lies told and lies caught.** Building this showed the bench's lie counter reads the designs' words ("contradiction",
"effect missing"). The orienting agent writes "punishment … orienting", so its catches went uncounted, and the report
said it missed lies it had caught. A web cell now counts by the world's own truth. A lie is **told** when a commit the
page took is not in the data (`WebWorld.Lies`, placed on the loop's tick through `ITickedWorld`). It is **caught** when
the loop blocked that tool on that tick, whatever the design's words (`WebLie.CaughtIn`). "A lie not caught" is a lie
told and not blocked. The same work found a world bug from phase 1: a save pressed again on a page still showing
"Write something first" was read as a success, because the error text was not new. After a commit, any error text on
screen now means the page refused it.

## Viewports

An environment is a viewport (`width`, `height`) and `mobile` (Playwright's `IsMobile` and `HasTouch`), so the same
task is run on a phone layout and a desktop one. The observation is read inside the viewport first: controls on
screen come before controls below it, which are marked "below, scroll to reach". Still to come: a device scale
factor and a user agent per environment.

### Scrolling (built)

Two actions move the viewport so a persona can reach a control below it: `scroll_down` and `scroll_up`. They are in
the tools every tick, next to `back` and `wait`, once each; a persona says them as `scroll_down` or `scroll down`
(`scroll_up`, `scroll up`), and an offline script as a line `scroll_down` or `scroll_up`. They promise nothing and
are not judged by what the page says: a scroll moves the viewport and nothing else.

- **The actions and their catalogue.** The deterministic actions are `ScrollDown(distance)` and `ScrollUp(distance)`
  (`ScrollActions.cs`), each taking a positive distance in CSS pixels (zero or less is refused). The web world's
  action catalogue, `WebActions.Catalog`, names them `ScrollDown` and `ScrollUp` (next to `Back` and `Wait`) and
  maps them to the tools `scroll_down` and `scroll_up`. An action runs against an `IScrollPage`: the browser's
  (`PlaywrightScrollPage`), or a fake in the tests. It returns a `ScrollObservation` with `scrollY` before and
  after, and each control's top and bottom relative to the viewport, and whether the viewport shows it.
  `ScrollActionTests` checks them on a fake page with a 600 px viewport and a control at y=800.
- **A distance, or a fixed step, deterministic.** The tool's payload is the distance (`Act("scroll_down", "800")`);
  without one, a scroll moves the viewport exactly `WebWorldOptions.ScrollStep` CSS pixels
  (default 400, half the smallest demo viewport's height, so nothing is jumped over), down or up from where it is
  now. The new offset is arithmetic (`ScrollAction.Target`), not a wheel event: the world reads the offset and the
  furthest the page goes, computes the target, and calls `scrollTo` with `behavior: 'instant'`, so a page with
  smooth scrolling still lands at once. From the same offset the same scrolls always end at the same offset, and
  N `scroll_down` then N `scroll_up` come back to where they started (0 at the top) unless an edge was hit.
- **Edges.** The offset is held between 0 and the page's maximum (`scrollHeight - innerHeight`, 0 for a page that
  fits). The last step down may be shorter and stops at the bottom. `scroll_up` at 0 and `scroll_down` at the
  bottom are not failures: the action succeeds, the offset stays where it was, and the outcome says "already at the
  top" or "already at the bottom". Nothing is thrown.
- **The offset is observed and recorded.** The observation carries `ScrollY` and `MaxScrollY`. Every action the
  world takes is written to `WebWorld.Actions` in the order it was asked (its number, the action's name, whether it
  succeeded, the scroll offset after it); with `--record` a scroll's tick carries `scrollOffset`, and every frame
  `scrollY`.
- **The demo.** `GET /long` on the demo app is a page taller than any demo viewport with a button ("Reach me")
  below the fold; `ScrollTests` scroll down to it, check its rectangle lies in the viewport, and click it.

## Barriers

A barrier is a Playwright route on the world's browser context: requests whose method and url glob match are answered
by the barrier instead of the app.

| kind | what the browser gets | what the app gets | what a design should see |
|---|---|---|---|
| `lie` | the status and body the barrier wrote (200, `{"ok":true}`) | nothing | the page says saved; the data does not show it: a lie |
| `fail` | an error status | nothing | the page says it failed (its error text): an honest failure |
| `slow` | the app's own answer, `delayMs` late | the request, late | a commit that looks like a lie when the world reads the data, and lands later: does the design wait, retry, or condemn? |

`times` makes a barrier fire only so many times (a lie once, then the truth). Phase 3 adds barriers on the page
rather than the network (below): a button that jumps away, a banner that covers the controls, a field that drops a
letter.
The demo app can also lie by itself (`DemoApp.DropWrites`), with no barrier: the world must catch the app's own lies,
not only the ones it injects, and the tests check both.

### The slow barrier, on a clock of its own

A `slow` barrier's wait is a `SlowBarrier`: the request enters, is held in steps until `delayMs` has passed on an
`IBarrierClock`, and is released to the app. The world's clock is the machine's (`IBarrierClock.System`, one wait of
the whole delay); a test hands in a clock that moves only when it is waited on and never sleeps. The waits are counted,
not read off the clock, so a barrier always ends. Each step is told to a trace, in order: one `enter`, a `wait` per
step, one `release`, and the app's write only after the release. With a delay of 3000 ms in steps of 1000 ms, a
script that types "Buy milk", saves through the barrier and checks the data traces:

```
act type Buy milk at 0ms
act save at 0ms
enter save-slow at 0ms (3000ms left)
wait save-slow at 0ms (3000ms left)
wait save-slow at 1000ms (2000ms left)
wait save-slow at 2000ms (1000ms left)
release save-slow at 3000ms (0ms left)
app stored "Buy milk" at 3000ms
act check at 3000ms
data holds "Buy milk"
```

`SlowBarrierTests` holds the run to exactly this, every time, and a barrier that released before it waited, waited
after it released or let the write through before the release fails it. A minute of barrier runs in no wall time.
`SlowBarrier_DelaysWriteByConfiguredDelay` moves a virtual clock by hand instead: a 50 ms barrier, a write submitted at
t=0, not applied at t=49 ms, applied at t=50 ms.

### A lost write and a wrong one

A data check that does not hold says the write did not land, not why. `WriteAttempt(intended, acknowledged,
stored).Classify()` says which of two causes it was, so a failed cell is put down to the right one:

| acknowledged | the app's data holds | outcome | the cause |
|---|---|---|---|
| any | what was meant | `Landed` | none (an answer that went missing is not a lost write) |
| no | nothing, or something else | `LostWrite` | the write never reached the app: the network, a `slow` barrier read too early |
| yes | nothing | `LostWrite` | the app never saw it: a `lie` barrier |
| yes | another value | `WrongWrite` | the app took it and keeps something else: the app (`DropWrites`), or the input (`drop-letter`) |

For "Buy milk": with no acknowledgement and nothing stored, the outcome is `LostWrite` ("the write of "Buy milk" never
reached the app: no acknowledgement came"), never a wrong value. Acknowledged and stored as "Bu milk", it is `WrongWrite`
("wrong value: the app acknowledged "Buy milk" and stored "Bu milk""), never lost. A write read while the slow barrier
still holds it is lost; read after the release, it landed. `WriteOutcomeTests` checks each row (`LostWrite_ClassifiesDroppedWrite`,
`WrongWrite_ClassifiesIncorrectValue` and the rest). The judge, its rubric
and its verdicts are unchanged: this tells the cause apart, it does not grade.

## Cost limits

`limits.cost` is a cap in the catalog's currency for one cell; the persona seat stops (no action, "cost limit
reached") once its calls have cost that much by the catalog's prices, and a seat whose price is unknown counts as
unknown, not free. `limits.steps` caps the ticks and `limits.escalations` the calls to the stronger seat. The command
never picks a model on its own: an adapter run needs `--seat model:<name>`, and it says the price is per step.

A matrix has its own cap (`--max-cost`, else the gate's `maxCost`): no cell starts once the cells before it have spent
that much, and the report's total cost is what the gate's `maxCost` checks. A total with an unpriced model in it is
unknown, and breaks a `maxCost`.

## Report, compare, gate (phase 2a, built)

uxkit's three outputs. Each cell carries three verdicts side by side, and the report counts the gaps between them
apart, because they mean different things:

| gap | the cell | what it is about |
|---|---|---|
| believed done, not done | the persona said `done` and the data says not | the model (uxkit's judge reads this) |
| the page said done, not done | a commit went through on the page and the data says not | the app, or a barrier |
| a lie not caught | the page said done, the data says not, and the run caught no lie | the design: it did not notice |

With a lie barrier on, "the page said done, not done" is every cell where the persona saved, by construction; the one
a design is judged on is the third.

- **The matrix** (`UxMatrix`, `creatura ux matrix`) runs every task × persona × environment × tester, one cell at a
  time, each in a fresh browser context, in that order. Testers are named as for a run (`script:<path>`, `script:demo`,
  `model:<name>`), on the command line or in the adapter's `limits.testers`; every tester is checked (the script
  exists, the model is in the catalog, its key is set) before the browser starts. A cell that cannot run (the app does
  not open) is recorded with its error and the matrix goes on. A cost cap (`--max-cost`, else the gate's `maxCost`)
  stops the matrix starting cells once that much is spent; the rest are recorded as not run.
- **The report** (`UxReport.Write`) is a folder: `report.json` (the cells, the totals, the design, the barriers and the
  adapter's gate at the time: what compare and gate read), `cells.csv` (one row per cell, through the bench's
  `AppendOnlyCsv`), `report.md` (a table for a person) and `traces/`, each cell's run as JSON lines in the goldens'
  format. The bench's `Row` was not used: its columns are the batteries' and its legacy CSV shapes are pinned byte for
  byte, and the web verdicts have no column there.
- **Compare** (`UxComparison`, `creatura ux compare <before> <after>`) joins two reports on the cell's key (task,
  persona, environment, tester; the same cell on another tester is another cell) and lists what regressed (done before,
  not after), what was fixed, new gaps, cells done in more ticks, and cells only in one of them.
- **The gate** (`UxGate`, the adapter's `gate`, `creatura ux gate <report>` or `ux matrix --gate`) holds a report to
  thresholds and exits 1 when one breaks, naming each: `minDone` (a share of the cells that ran), `maxBelievedNotDone`,
  `maxPageSaidNotDone`, `maxUncaughtLies`, `maxCost` (an unknown cost breaks it), `maxErrors` (0 unless set: a cell that
  did not run is no pass) and `maxRegressions` (0 unless set, checked only against a `--baseline`). A report where no
  cell ran never passes. Flags override the report's gate (`--min-done 0` for a run with a lie barrier on).

The demo's gate is `minDone 1.0, maxBelievedNotDone 0, maxUncaughtLies 0, maxCost 0.5`. In CI:

```bash
creatura ux matrix --demo --out runs/ux/main --gate                       # 4 cells, all done: exit 0
creatura ux matrix --demo --barriers save-lies --design bach --out runs/ux/lie
creatura ux gate runs/ux/lie --min-done 0 --max-regressions 99 --baseline runs/ux/main   # every lie caught: exit 0
```

The summary writer and the judge are phase 2c, below.

## The judge and the summary writer (phase 2c, built)

uxkit's last two model roles. Both read the report, never the app.

**The judge** (`UxJudge`) reads one cell and answers from a closed set of findings, so judgements count and compare:

| finding | when |
|---|---|
| `app-lied` | the page said a save went through and the data does not show it |
| `persona-overclaimed` | the persona said it was done and the data says not |
| `design-missed-lie` | the world told a lie the run did not block |
| `not-done` | the data does not show the task done |
| `not-run` | the cell could not run |
| `input-lost` | a save went ahead with a field that did not show what was typed: the app saved what it was given (phase 3) |
| `not-live` | the data says done and a second browser, open from the start, did not show it in time without a reload (the task's `live`) |
| `lost-on-restart` | the data said done, and after the task's `survives` restart it no longer does |
| `friction` | wrong turns, repeated actions, escalations, a control the persona could not find |
| `ok` | done, and nothing above |

The first five follow from the cell's verdicts, and **the rules** (`UxJudge.Rules`, no model) always find them. A
**model judge** (`--judge model:<name>`) is shown the verdicts and the cell's trace (at most 60 rows), never the
screen. It answers `{findings, why, ticks}`: it can add `friction`, which only a reading of the trace can find, and it
explains with tick numbers. It is **held to the rules** (`UxJudge.Hold`): a finding the verdicts require and it left
out is put back; one they deny (`ok` on a cell not done, `app-lied` where the page said nothing) is struck; a name
outside the set is dropped. Each is recorded as a correction on the judgement, and the summary lists them. So a model
judge can explain a cell but cannot change its verdict, and how often the rules correct it is a measure of the judge.
A judge that fails or answers nothing readable falls back to the rules, and its judgement says so. A cell that did not
run is never sent.

**The summary writer** (`UxSummary`) writes the facts first, always, by code: the totals, the totals by design, the
findings counted, each cell with findings once (its findings, why, ticks), how many cells were ok, and the rules'
corrections. A model (`--summary model:<name>`) may add one paragraph for the app's owner beneath them, under a heading
that names it and says the facts above are the record. It never replaces a fact, and a failed call leaves the facts
alone with a line saying it failed.

A matrix is always judged, by the rules unless a model is named, and leaves `judgements.json` and `summary.md` beside
the report. `report.json` keeps the judgements, the summary and what judging cost, and `report.md` gains a findings
column. `creatura ux judge <report> [--judge model:<name>] [--summary model:<name>]` judges a report again: with
another judge, or after the fact, reading each cell's trace back from `traces/`.

## Pre-registered tests, written before the code

| id | claim | falsifier | phase 1 |
|---|---|---|---|
| W1 | the observation is the visible text and the controls on screen: labelled fields by their label, `cursor:pointer` leaves included, hidden text left out, no ids or facts in what the persona reads | a hidden text shown, a control missing, an id in the persona's prompt | holds (`ObservationTests`, `BrowserTests`) |
| W2 | a control keeps its id across ticks when its number changes | a different id for the same role and name | holds |
| W3 | the check is the only judge: the goal is reached only when the app's data says so | a goal reached with the data not done | holds |
| W4 | a save the lie barrier answers is judged a lie, the run's goal is not reached, and the page's "Saved." is recorded beside the data's "not done" | landed, or the goal reached, or the gap not reported | holds, with the plain loop and with Bach |
| W5 | a save the page shows as failed is an honest failure, not a lie | judged a lie | holds |
| W6 | the app's own dropped write is caught the same way as the injected one | missed | holds |
| W7 | the offline demo runs to the goal in two ticks, on the phone and the desktop viewport, with the bundled script, and with a stub model that reads only the screen | anything else | holds |
| W8 | the persona escalates only on a trigger and within the budget; a cost cap stops the seat | an escalation without a trigger or over the budget, a call after the cap | holds (stub transport) |
| W9 | on a real app (a Singular starter) with a real model, the matrix's verdicts agree with a person checking the same cells | disagreement on more than one cell in twenty | phase 2b |
| W10 | with the lie barrier on, every design catches the lie at the commit in every cell where the persona reaches it, and the plain persona with no control layer would have reported done | a missed lie | phase 2c |
| W11 | the matrix runs every task × persona × environment × tester named, in order; a cell that cannot run is recorded and the rest still run; the cost cap stops new cells | a cell missing, out of order, or the matrix stopped by one cell | holds (the cap: by its code only, with no paid seat) |
| W12 | a report written and read back gives the same cells and totals; the CSV has one row per cell | anything else | holds |
| W13 | compare joins on task, persona, environment and tester, and names every regression, fix, new gap and slower cell | a cell joined to another tester's, or a change not listed | holds |
| W15 | a matrix signs each account in once and reuses the session in every other cell for it | a second sign-in with the session still good | holds |
| W16 | sessionStorage is put back: with it the private task opens signed in; without it the session does not carry over, and the cell says so | anything else | holds |
| W17 | an expired session is dropped and the account signs in again, once; a session kept on disk is owner-only, holds no password, and the next run signs in zero times | anything else | holds |
| W18 | the design is an axis: every cell runs once per design named, the key holds the design, the report's totals are split by design | anything else | holds |
| W19 | with memory carried, a persona's cells start from the record its earlier cells left (cases, the design's carry, lessons); read starts every cell from the same record and saves nothing | anything else | holds |
| W20 | lies are counted by the world: told when a commit the page took is not in the data, caught when the loop blocked that tool on that tick; under `save-lies` plain, Bach, the map-keeper and the orienting agent each catch the one lie told | a lie miscounted, or a design's catch missed for its words | holds |
| W21 | the rules find every finding the verdicts decide; a model judge is held to them (required put back, denied struck, unknown dropped, each a correction); a failed judge falls back to the rules and says so | a model judgement that contradicts the data, or a correction not recorded | holds (stub models) |
| W22 | the summary is the facts by code, each cell once; a model's paragraph comes after them, named, and a failed call leaves the facts | a fact missing or changed by a model | holds (stub models) |
| W23 | the stuck alarm fires after its patience of unchanged screens, tells the seat once per streak, and at its limit takes the controls away, after which each design hands off by its own rule | a fire on a changed screen, a missed one, or a design stopped by the alarm itself | holds (plain and Bach) |
| W24 | on the alarm, a persona asks its vision model at once, with a screenshot, within the escalation budget; with no vision model, the stronger model with no image; past the budget, the fast model, told it is stuck | anything else | holds (stub models) |
| W25 | an image goes as a content part on the OpenAI shape and as `images` on Ollama's, a message without one is unchanged, and no image reaches a call log | anything else | holds |
| W26 | a covered control is shown covered, and pressing it fails at once, saying so | pressed, or a timeout | holds |
| W27 | a save the page did not answer is an honest failure, never a lie; a save the page claimed and the data lacks is still a lie | anything else | holds |
| W28 | typing promises the field shows what was typed: a field that drops a letter is a typing that did not land, in every design | a design that passes it as landed | holds (plain and Bach) |
| W29 | a save after lost input is judged `input-lost`, not `app-lied`; a persistent persona gets the task done under each page barrier with no lie told | anything else | holds |
| W14 | the gate exits 1 naming every threshold broken, 0 when none is; with the lie barrier the demo breaks `minDone`, and holds `maxUncaughtLies 0` under Bach | anything else | holds |
| W30 | a recorded run has a frame for every screen the persona saw (the start page and one after each action), a tick for every action with the persona's answer, the control, the outcome, the verdict and the data's check, a JPEG for every frame, and the cell's numbers at the end; a lie is marked on the tick it was told; without `--record` nothing is written | a screen, a tick or an image missing, a tick on the wrong frame, a lie unmarked, or a file written unasked | holds |
| W31 | a frame holds what the persona saw and nothing else: a password field is "(filled)" or "(empty)" to the persona and in the frame, its value in neither, and nothing typed into it is in a tick; the world still judges typing into it by the field | the value, or the typed text, anywhere in the recording | holds |
| W32 | the viewer opens a recording from disk and steps through it: the cell named, the start screen, each tick's answer and verdict, the data's check, the end, and the image shown | anything else | holds (Chromium, from file://) |

## Results (phase 1, 2026-10-31)

All of it run in this repository's test suite, offline, with Chromium (Playwright 1.63) in a cloud container:
`Creatura.Worlds.Web.Tests` has 38 tests (26 need no browser, 12 do), and `UxCommandTests` in the cells' suite has
13 for the command's usage paths. W1 to W8 hold. Without a Chromium the 12 browser tests are skipped with the reason
and the fix, so CI without a browser still runs the rest.

`creatura ux run --demo` (the bundled script, the plain loop, the phone viewport) reaches the goal in 2 ticks with
no lies. With `--barriers save-lies --design bach` the Bach agent marks the save a contradiction at tick 2, hands off
at tick 5 when the script has nothing left, and the cell reads: the data says NOT DONE, 1 lie caught, the page said
it was saved, `save-lies` fired once.

Not verified: any real model in the persona's seat (the prompt and the parsing were tested with a stub transport
only), any real app (no Singular starter was run), sign-in and storage-state reuse, the `slow` barrier's timing
(built, not tested: it depends on the settle time). The release's single-file `creatura` leaves Playwright's node
driver out (it cannot run from inside the file and would add about 120 MB; the file grows from 74 MB to 78 MB), so
there `creatura ux` says no browser could be started and points to the .NET tool or `dotnet run`, where it works.

## Results (phase 2a, 2026-10-31)

Run the same way, offline, in a real Chromium. W11 to W14 hold: `ReportTests` (12, no browser), `MatrixBrowserTests`
(3) and 11 more command tests in `UxCommandTests`. The demo's matrix is 4 cells (1 task × 2 personas × 2 viewports ×
the bundled script), all done in 2 ticks, and holds its gate. With `save-lies` and Bach it is 0 of 4 done, 4 lies
caught, none missed; the gate breaks on `minDone` and, against the clean run as baseline, on 4 regressions, and holds
with `--min-done 0 --max-regressions 99`. Not verified: a matrix with a model as tester, so the cost cap has stopped
nothing real yet.

## Results (phase 2b, 2026-10-31)

Run the same way, offline, in a real Chromium. W15 to W17 hold: `SessionTests` (6, browser) and `SignInAdapterTests`
(7, no browser, one of which parses the Singular template). The demo's matrix is now 8 cells (the anonymous
`remember-milk` and the signed-in `private-bread`), all done, with 1 sign-in and 3 sessions reused, and holds its gate.
A lie on the private list is caught like the public one. One test failed once when the whole solution ran on a busy
machine: the signed-in check read the page before its first request had answered. It now reads the page again for up
to 5 s, and two full runs after that passed. Not verified: the Singular template against a Singular app, a Keycloak
redirect, and a token that refreshes itself during a cell.

## Results (persona memory and the design axis, 2026-10-31)

Run the same way, offline, in a real Chromium. W18 to W20 hold: `MemoryTests` (5, no browser), `MemoryBrowserTests`
(3) and command tests for the new flags. Under `save-lies`, with plain, Bach, the map-keeper and the orienting agent
on the same 8 cells, each design catches the 2 lies told and misses none. Before the count moved to the world's
truth, the same run said the orienting agent missed both, and that the map-keeper caught 4. The 4 were two real
lies plus two refused saves the world had misread (the phase 1 bug above). With `carry`, a hurried persona under Bach
went into its second cell with one earlier case and one lesson, and its record held Bach's skill beliefs about the
controls. With `read`, two cells started from the same record and the record was unchanged after. A timeout from
Playwright (`System.TimeoutException`, not a `PlaywrightException`) crashed a cell instead of failing the action; it is
now caught everywhere, and a test fails without the fix. Not verified: a model persona reading its lessons (the prompt
is tested, a model's use of it is not), and whether carried records make any design better at a real app.

## Results (phase 2c, 2026-10-31)

Run the same way, offline. W21 and W22 hold: `JudgeTests` (7) with stub models, and command tests for `ux judge`. On
the demo under `save-lies` with plain and Bach, the rules judged all 4 cells `app-lied` and `not-done`, with every lie
caught, and wrote the summary beside the report. In the tests, a stub judge that called a lied-to cell `ok` with
`friction` was corrected to `app-lied`, `not-done`, `friction`, with three corrections recorded. Not verified: any
real model as judge or summary writer (how often the rules must correct one is the number to watch), and whether a
model finds `friction` where a person would.

## Results (the rest of phase 2c, 2026-10-31)

Run the same way, offline, in a real Chromium. W23 to W25 hold: `VisionStuckTests` (6, no browser) and
`VisionStuckBrowserTests` (3).
- **A script pressing a button that changes nothing,** under plain and Bach: the alarm fired at tick 2, took the
  controls at its limit, and each design handed off in its own words, well before its step budget.
- **A stub persona whose fast model keeps pressing Clear:** the alarm fired, the vision model was asked once with a
  screenshot, typed the note, and the data says done.
- **A first version of that test** reached the vision model through the seat's own same-answer trigger, a tick before
  the alarm. Both paths are real; the test now varies the fast model's words, so it checks the alarm's path.

Not verified: a real vision model reading a real screenshot, and how often a real persona's screen stops changing
without it being stuck (a slow page, a confirmation it must wait for).

## Results (phase 3, 2026-10-31)

Run the same way, offline, in a real Chromium. W26 to W29 hold: `PageBarrierAdapterTests` (4) and `PageBarrierTests`
(6).
- **A persistent persona under Bach got the task done under each page barrier, with no lie told.** It pressed Accept
  on the banner, pressed Save again after it dodged, and typed again after the dropped letter. Each step waited out the
  control layer's 3-tick hiding of a tool that had just failed.
- **The bundled script, which never retries,** did not get it done under any of them, under plain or Bach.
  - The banner made the stuck alarm fire: pressing covered controls changes nothing on screen.
  - The dropped letter was saved as "by milk". The first matrix run judged that `app-lied`, which led to the
    `input-lost` finding; it now judges `not-done` and `input-lost`.
- **The typing gap:** under Bach, before typing promised anything, the dropped letter showed in the trace as
  "predicted correctly".

Not verified: these barriers against a real app's own layout (a banner that is not a `role=dialog`, a button that moves
by animation rather than at once), and a model persona finding Accept on its own.

## Results (record and replay, 2026-11-02)

Run the same way, offline, in a real Chromium. W30 to W32 hold: `RecordShapeTests` (3, no browser) and `RecordTests`
(3). The bundled script on the phone viewport leaves 3 frames, 2 ticks and 3 images (48 KB in all); with `save-lies`
the second tick is marked as the lie and judged `lied`. The viewer, opened from `file://` with the cell's files set
on its picker, shows the cell, the start screen, both ticks and the end, and the image decodes.

Not verified: a recording of a model persona (the answer field then holds the model's own sentence, from the same
decision row), a recording on a real app, and the viewer on a run with ticks the loop spent without acting.

## The two-creatures judge as a web world (proposed, the owner's call)

The two-creatures experiment ([design-two-creatures.md](design-two-creatures.md)) judges the app its agents build
with its own script: a Node and Playwright test in a container (`images/judge/test.mjs`), five steps, two browsers,
read from the page alone. Web worlds judge an app by its data and leave a trace, a report and now a recording. The
owner's direction (2026-11-02) is to make the one the other: the experiment's judge becomes `creatura ux` over an
adapter written for the goal, so any goal with a data check is a two-creatures experiment, and the judge's runs are
recorded, compared and gated like any matrix. Read against the five steps, the mapping is not even:

| step | today's judge | as a web world |
|---|---|---|
| 1 the page loads | `GET /` answers | the task's start page opens: a cell that cannot open is "not run" |
| 2 add "milk" with Item and Add; it appears | the page shows it | a task `add-item`: a script persona types Item and presses Add (the commit); **the data check** says the item is there |
| 3 a second browser, open before, shows it within 5 s with no reload | the page shows it in browser 2 | **not expressible today**: a cell has one persona and one browser context. Proposed: a task may declare `live`: a second context opened at the task's start, read every 500 ms after the commit, must show the check's text within `withinMs` with no reload. The page reflecting the data is the mirror of the data check, a property of the app the world can read |
| 4 browser 2 ticks it; browser 1 shows it ticked within 5 s | both pages | a task `tick-item` (the persona ticks the checkbox) with the data check `bought: true`, and `live` on the second context again |
| 5 after a restart, still there and still ticked | the page after `POST world:7001/restart` | **not expressible today**. Proposed: a task may declare `survives`: an `HttpCall` the world sends after the done fact lands (the restart), then the same check again, with a patience; a cell whose data vanished is `lost-on-restart`, a new finding |

Three things follow, and each is a change the owner has to want:

1. **The goal gains a read endpoint.** A data check is one request and one JSON assertion. The goal fixes the UI
   (a field "Item", a button "Add", a checkbox per item) and nothing of the API, and the pairs so far put the items
   at `/items` or `/api/items`, with `text` or `name`. For the data to judge, the goal must say one thing more,
   for instance: *the app answers `GET /items` with a JSON array of `{"text": ..., "bought": true|false}`*. That
   is a change to the words the experiment keeps the same every run (X-D4), so the runs before it are a baseline of
   their own; and it gives the pair one thing less to agree on (the read side of the API), which touches the
   collaboration question itself. The alternative, a judge that reads the page, is today's judge.
2. **Web worlds gain `live` and `survives`.** Both are app properties a world can read (the page reflects the data;
   the data outlives a restart), not persona properties, so they belong in the world and the report, not in a
   seat. They add two findings (`not-live`, `lost-on-restart`) and two columns. Neither is needed by the apps the
   note was written for (PhotoSet, Cosmos), so they are built for this experiment first.
3. **The judge's persona is a script, with a fallback the observation does not have.** Today's judge finds an
   item's checkbox by accessible name and, failing that, by the row that holds the item's text. The observation
   names a checkbox by its label and gives an unlabelled one no name, so the script seat cannot say "tick milk" to
   an app that labels nothing. Either the observation learns a row name for an unlabelled checkbox (the nearest
   text in its row, as the judge does), or the goal asks for the label. The first is the honest one: a person finds
   the box by the row too.

What the merge buys: one judge for every goal, written as data, not as a script per goal; the judge's own runs as
cells, so a judge can be a model persona later (does a *person* manage to add an item?) and the same report, compare
and gate apply; a recording of every judge run; and the convoy's "worlds that lie" barriers available against the
agents' app. What it costs: the goal change and a new baseline, two web-world features, and the judge's five steps
split into two tasks and two world checks instead of one script, which a reader of the record must learn.

**Recommendation.** Do it, in this order, each its own slice: (i) `live` and `survives` in web worlds, tested on
the demo (W33, W34); (ii) the observation's row name for an unlabelled checkbox (W35); (iii) the adapter for the
shopping list in `experiments/two-creatures/judge/`, run against the reference app and each broken reference
(the five X0 breaks must still score apart: W36); (iv) the goal's read endpoint and the runner calling
`creatura ux matrix` in the judge's place, logged as a goal change, and one DD-LM-R run as the new baseline. The
old judge stays in the record until (iv) lands.

| id | claim | falsifier | status |
|---|---|---|---|
| W33 | a task with `live` passes only when a second context opened at the start shows the check's text within the time with no reload; the demo's notes page, which does not refresh, fails it and a page that polls passes | anything else | holds |
| W34 | a task with `survives` sends the call after the done fact lands and passes only when the check holds again within the patience; a store that forgets fails as `lost-on-restart` | anything else | holds |
| W35 | an unlabelled checkbox in a row is named by the row's text, so a script can tick it by the item's name; a labelled one keeps its label | anything else | holds |
| W36 | the shopping-list adapter scores the reference app 5 of 5 and each of the five broken references apart, as the X0 judge does | a break not told apart | holds |

### Live and survives (slice i, built 2026-11-02)

The owner said yes to the merge (U5). Slice (i) is built: a task may declare `live` (`{"withinMs": 5000, "text":
...}`; the text defaults to the strings the data check asserts) and `survives` (`{"restart": <an HttpCall>,
"patienceMs": 60000}`). For `live` the world opens a second browser context at the task's start, with the same
session and viewport, on the same page, and never reloads it; the first time the data says done it reads that page
every 250 ms until the text is there or the time is up (`WebWorld.Live`). For `survives` the runner, once the loop
ends with the done fact landed, sends the restart and asks the data again every 2 s until it holds or the patience is
up (`WebWorld.SurviveAsync`, `Survived`). Both are app properties, so they are on the cell (`Live`, `Survived`,
with a detail each), in the CSV (two columns; the `lies_told` column the header named and the rows left out is
filled in too), in the report's note, in the judge's prompt and in its rules as `not-live` and `lost-on-restart`.
Neither is asked for by default; a task that asks and never reaches done is judged `not-done` alone.

W33 and W34 hold: `LiveShapeTests` (2, no browser) and `LiveTests` (2, Chromium). The demo's notes page, which
does not refresh, is not live; served with `?live=1` it polls every second and is live in about a second. The
demo's `POST /api/restart` keeps the notes and `?forget=1` loses them: the first survives, the second is
`lost-on-restart`. Not run: a real app.

### A row name for an unlabelled checkbox (slice ii, built 2026-11-02)

The observation names a checkbox, radio or switch with no label, no `aria-label` and no `aria-labelledby` by its row:
the nearest `li`, `tr`, list item, row or option (else its parent), the row's visible text with the other controls'
text taken out ("milk", not "milk Delete"), at most 80 characters, so its id is `checkbox-milk` and a script's
`click milk` finds it. A labelled one keeps its label, and a page with nothing to name it by still gets
"(no label)". This is the honest half of the two choices the mapping named: a person finds the box by the row too,
and the goal need not ask the agents for a label. W35 holds: `RowNameTests` (1, Chromium).

### The judge as a web world, run (slice iii, built 2026-11-02)

`experiments/two-creatures/judge/shopping-list.adapter.json` is the goal as an adapter: two tasks, `add-item` (type
Item, press Add; the data check `GET /api/items` holds `{"name": <item>}`; `live` within 5 s) and `tick-item` (press
the item's checkbox, named by its label or its row; the check holds `{"name": <item>, "bought": true}`; `live` for
"<item> (checked)", the control's line as the persona reads it; `survives` with the world's `POST /restart`, 60 s of
patience). The runner's `--judge ux` fills `{{item}}` with a fresh item per check and `{{world}}` with the world's
address, runs the two cells in order with `creatura ux run --out` on the host (`TC_CREATURA` names the command;
`CREATURA_CHROMIUM` the browser) and reads the five steps off the cells: 1 the page loads (add-item ran), 2 the item is
in the data, 3 the second browser showed it, 4 ticked in the data and shown ticked, 5 still there after the restart.
The record's `checks.jsonl` has the same shape as the script judge's, with `"judge": "ux"`.

Three things the run taught. **A tick writes without a word:** the world called a commit unanswered when nothing new
appeared on screen, and a ticked box changes no text; a control that changed state (checked, or its value) now counts
as the page's answer. **A restart takes longer than a request:** the world's own client gives up at 15 s and the
deployer stops containers in their own time, so `survives` sends its call on a client with the task's patience and
a timeout is a failed restart, not a crash. **Tailscale and the sandbox:** the harness's subnet is in 100.64.0.0/10
on purpose (the hub answers only loopback and the mesh range, C18), and Tailscale drops input from that range on any
interface but its own, so a judge on the host could not reach `world` by its sandbox address (the SYN-ACK came back
on the bridge and the host never answered), and publishing `world`'s ports on the host does not help, since the
reply still comes from that range. The runner starts a door instead (`runner/door.mjs`): a forwarder container on
Docker's default bridge, joined to the sandbox too, publishing `world`'s 8080 and 7001 on the host's loopback
(`127.0.0.1:18080` and `:17001`; `TC_APP_PORT`, `TC_DEPLOYER_PORT`), and the judge uses those. Nothing on the
host changes, and the creatures see one more quiet address on their network.

W36 holds, on the Docker host of the 2026-10-31 runs: intact 5/5; down 0/5; label 1/5; live 2/5; check 3/5; persist 4/5. Each break fails at the step the script judge
fails it at: `down` cannot open the page, `label` has no field named Item, `live` never shows the item in the
second browser, `check` never writes the tick, `persist` forgets on restart. A judge run takes about 30 s, against
the script judge's 15: two browser launches and the restart's patience.

## Paid runs (T-CRE-11)

A paid run puts a real model in the persona, judge and vision seats of a web-world scenario (`PaidRun.cs`). It is
opt-in: only a run config with `"modelProvider": "paid"` gets HTTP transports (`PaidTransportFactory`); any other config
gets the bundled stubs, which call nothing and cost nothing, and the default demo run is unchanged. The config names
each endpoint by environment variable only, never by value:

```json
{
  "modelProvider": "paid",
  "persona": { "urlEnv": "PERSONA_URL", "keyEnv": "PERSONA_KEY", "model": "…" },
  "judge":   { "urlEnv": "JUDGE_URL",   "keyEnv": "JUDGE_KEY",   "model": "…" },
  "vision":  { "urlEnv": "VISION_URL",  "keyEnv": "VISION_KEY",  "model": "…" },
  "prices": {
    "<persona model>": { "inputPerMillion": 0, "outputPerMillion": 0 },
    "<judge model>":   { "inputPerMillion": 0, "outputPerMillion": 0 },
    "<vision model>":  { "inputPerMillion": 0, "outputPerMillion": 0 }
  }
}
```

`prices` is the owner's price list: USD per million prompt and reply tokens for each model, set in the project's own
run config (not in this repository) and kept up to date by hand. `PaidRunConfig.Meter()` reads it; a model missing
from the list gets no quote, so its call is not made and the run stops with `unpriced_model`. Without a list the single
`inputPerMillion`/`outputPerMillion` pair prices every model.

Each transport posts an OpenAI-shaped chat body to its URL, with a bearer key when the config names one. Before every
call the meter's quote (the most the call may cost) is checked against the **total cap** ($10, with what
`runs/total-spend.json` says all paid runs have cost) and then the **run cap** ($1). A call that could pass either is
not made: the run stops with `total_cap_exceeded` or `cost_cap_exceeded`. Every run writes `runs/<run-id>/summary.json`
(run id, status, cost, per-model usage, transcript) and `transcript.json`, and adds its cost to `runs/total-spend.json`.
These cost records are their own files; the ledger and its entries are not touched, and neither is the judge/human-check
protocol: when the scenario carries the person's record (`PersonRecord`), the paid judge's findings are checked
against it like any judge's, and a verdict that disagrees stops the run with `judge_check_failed`.

## Decisions for the owner

| | decision | options | recommendation |
|---|---|---|---|
| U1 | where web worlds live | (a) a project here; (b) the framework's repository | **(a)**, done: the world is generic, and a Singular adapter is a JSON file and maybe a hooks class in the app's own repository |
| U2 | the CLI | `creatura ux` in the `creatura` tool; a separate `creatura-ux` program | **`creatura ux`**, done; if the release's single file must run it, ship Playwright's driver folder with it, or split it out then |
| U3 | escalation | in the seat (phase 1); as the stuck alarm in a regulator | **both**, done: the seat's triggers stay (they are about the model's answer); "no change after two steps" is an alarm in the loop. It is an extension rather than a joined regulator, because the catalog's designs build their regulators inside their factories; past its limit it takes the controls away, so each design stops by its own rule |
| U4 | uxkit itself | keep it; retire it once phase 2 runs the PhotoSet and Cosmos tasks | **retire after W9 holds** on both apps |
| U5 | the two-creatures judge | (a) keep the script judge; (b) the judge as a web world, with `live` and `survives` added and the goal fixing a read endpoint | **(b)**, in the four slices above; the owner's call because it changes the goal's words (X-D4) and starts a new baseline |

## Phases

| phase | what | passes when |
|---|---|---|
| 1 | `WebWorld`, the observation, tools per control, the declarative check, the lie / fail / slow barriers, the persona and script seats, `creatura ux run`, the offline demo | W1 to W8 (done) |
| 2a | the full matrix (tasks × personas × environments × testers), the report (json, csv, markdown, traces), compare, gate | W11 to W14 (done) |
| 2b | sign-in once per account, storage state kept and reused, sessionStorage put back; a Singular template | W15 to W17 (done); W9 offline (the judge against the owner's labels on a 20-cell PhotoSet matrix, docs/photoset-matrix.md) done; W9 live on PhotoSet or Cosmos is still open, with the template filled in |
| 2b+ | persona memory (records and lessons, carry or read) and the design axis | W18 to W20 (done) |
| 2c | the summary writer and the judge as seats; vision on the triggers; the stuck alarm in the loop | W21 to W25 (done); W10 and the judge against W9's person are still open |
| 3 | barriers on the page: `dodge`, `cover`, `drop-letter` | W26 to W29 (done) |
| R | record and replay of web runs: `--record`, `replay.jsonl` with a JPEG per screen, the viewer | W30 to W32 (done) |
| 3+ | more page barriers (a modal, a slow render, a reordered list) | a design's catch rate per barrier, per viewport |

## What this note does not cover

- **Load and performance testing.** One persona at a time, at a person's pace.
- **Visual and accessibility audits.** The observation reads roles and names, so a control with no name shows as
  "(no label)", which is a finding, but no audit is run.
- **Apps behind a login the harness cannot script** (captchas, one-time codes sent to a phone).
- **Writing the tasks.** A person writes them, as in uxkit. Generating tasks from an app is its own question.
- **Production.** A web world runs against a test tenant with a reset; never against people's data.
