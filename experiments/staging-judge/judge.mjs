#!/usr/bin/env node
// The staging progress judge (experiments/staging-judge/README.md). For each goal in goals/staging.json a creature with
// a real browser (the web world: `creatura ux run`, a DeepSeek persona, recorded) tries what the customer asked for on
// staging, and independent judges read the record and the screenshots and say pass, fail or unclear, as the customer
// would. Merged code and anyone's own report count for nothing here: only what the browser saw.
//
//   node experiments/staging-judge/judge.mjs [--goals <file>] [--only <id>[,<id>]] [--cap <usd>] [--out <dir>] [--no-log]
//
// Needs DEEPSEEK_API_KEY. A second judge (GPT mini) joins when STAGING_JUDGE_GPT_KEY or LITELLM_API_KEY is set, with
// STAGING_JUDGE_GPT_URL or LITELLM_BASE_URL (an OpenAI-compatible /v1 base) and STAGING_JUDGE_GPT_MODEL (default
// gpt-4.1-mini). The run fails closed: no call is made whose worst case would take the run past --cap (default 0.50
// USD), and a goal that cannot be run under the cap is recorded as "not run: spend cap", with exit code 3.

import { execFileSync, spawnSync } from "node:child_process";
import { copyFileSync, existsSync, mkdirSync, readFileSync, readdirSync, writeFileSync, statSync } from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { homedir } from "node:os";
import { fileURLToPath } from "node:url";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, "..", "..");

const args = process.argv.slice(2);
const opt = (name, fallback) => { const i = args.indexOf(name); return i >= 0 && i + 1 < args.length ? args[i + 1] : fallback; };
const flag = (name) => args.includes(name);

const CAP = Number(opt("--cap", process.env.STAGING_JUDGE_CAP ?? "0.50"));
const goalsFile = resolve(opt("--goals", join(HERE, "goals", "staging.json")));
const only = opt("--only", "")?.split(",").filter(Boolean) ?? [];
const stamp = new Date().toISOString().replace(/[-:]/g, "").replace(/\..*/, "").replace("T", "-");
const out = resolve(opt("--out", join(HERE, "results", stamp)));
const cliDir = resolve(process.env.STAGING_JUDGE_CLI_DIR ?? join(HERE, "state", "cli"));
const browser = process.env.CREATURA_CHROMIUM ?? ["/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser"].find(existsSync);

// ---- the models and their prices --------------------------------------------------------------------------------
// USD per million tokens. These are deliberately on the high side of the providers' lists: the cap is checked against
// these numbers, so an over-estimate stops a run early, never late. Reasoning tokens are billed as output.
const DEEPSEEK = {
  label: "DeepSeek v4-flash", name: "deepseek-v4-flash", model: "deepseek-v4-flash",
  url: "https://api.deepseek.com", key: process.env.DEEPSEEK_API_KEY, inPerM: 0.30, outPerM: 1.20,
  extra: { reasoning_effort: "low" },
};
const gptKey = process.env.STAGING_JUDGE_GPT_KEY ?? process.env.LITELLM_API_KEY;
const gptUrl = process.env.STAGING_JUDGE_GPT_URL ?? process.env.LITELLM_BASE_URL;
const GPT = gptKey && gptUrl ? {
  label: "GPT mini", name: process.env.STAGING_JUDGE_GPT_MODEL ?? "gpt-4.1-mini", model: process.env.STAGING_JUDGE_GPT_MODEL ?? "gpt-4.1-mini",
  url: gptUrl.replace(/\/v1\/?$/, "").replace(/\/$/, ""), key: gptKey, inPerM: 0.40, outPerM: 1.60, extra: {},
} : null;
const JUDGES = [DEEPSEEK, ...(GPT ? [GPT] : [])];

const PERSONA_CAP_PER_GOAL = 0.05;   // the persona's own cap for one goal (limits.cost in the adapter)
const JUDGE_MAX_TOKENS = 1500;
const IMAGE_TOKENS = 1600;           // a worst-case allowance per screenshot in a judge's prompt
const CELL_TIMEOUT_MS = 6 * 60 * 1000;

if (!DEEPSEEK.key) { console.error("staging-judge: DEEPSEEK_API_KEY is not set"); process.exit(2); }
if (!(CAP > 0)) { console.error("staging-judge: --cap must be a positive number of USD"); process.exit(2); }
if (!existsSync(join(cliDir, "Creatura.Cli.dll"))) { console.error(`staging-judge: no Creatura.Cli.dll in ${cliDir} (run-staging-judge.sh publishes it)`); process.exit(2); }

// ---- the spend ledger: fail closed -------------------------------------------------------------------------------
const spend = { usd: 0, prompt: 0, completion: 0, calls: 0, capped: false, byModel: {} };
const priceOf = (m, p, c) => (p * m.inPerM + c * m.outPerM) / 1e6;
function charge(m, p, c) {
  spend.usd += priceOf(m, p, c); spend.prompt += p; spend.completion += c; spend.calls += 1;
  const b = (spend.byModel[m.label] ??= { prompt: 0, completion: 0, calls: 0, usd: 0 });
  b.prompt += p; b.completion += c; b.calls += 1; b.usd += priceOf(m, p, c);
}
const left = () => CAP - spend.usd;

// ---- the persona's catalog: models.json beside the CLI ------------------------------------------------------------
function writeCatalog() {
  const sample = JSON.parse(readFileSync(join(ROOT, "samples", "models.json"), "utf8"));
  const rows = sample.models.filter((r) => r.name !== DEEPSEEK.name);
  rows.push({
    name: DEEPSEEK.name, provider: "openai", baseUrl: DEEPSEEK.url, model: DEEPSEEK.model, keyEnv: "DEEPSEEK_API_KEY",
    nativeTools: false, reasoning: true, vision: true, inputPerMillion: DEEPSEEK.inPerM, outputPerMillion: DEEPSEEK.outPerM,
    sheet: { contextWindow: 1048576, caveat: "staging-judge: prices set high on purpose, so the cap errs early" },
  });
  writeFileSync(join(cliDir, "models.json"), JSON.stringify({ models: rows }, null, 2));
}

// ---- one goal in the browser ---------------------------------------------------------------------------------------
const NEVER = { method: "GET", url: "/", path: "stagingJudgeNeverDone", exists: true };   // read-only goals: the data never says done; the judges decide
const READ_ONLY = ["POST", "PUT", "PATCH", "DELETE"].map((m) => ({ id: `no-${m.toLowerCase()}`, kind: "fail", method: m, url: "**", status: 403, body: "{\"error\":\"read-only judge\"}" }));

function runCell(goal, dir, personaCap) {
  const base = new URL(goal.url);
  const adapter = {
    app: goal.project.toLowerCase(),
    baseUrl: `${base.origin}/`,
    personas: [{ id: "customer", description: `${goal.persona} Never type personal data, never pay, never send a form; only look.` }],
    environments: [{ id: "desktop", width: 1280, height: 800 }],
    tasks: [{ id: goal.id, prompt: goal.task, start: base.pathname + base.search, commits: [], check: NEVER }],
    limits: { steps: goal.ticks ?? 8, escalations: 0, stuckPatience: 3, stuckLimit: 6, cost: Number(personaCap.toFixed(4)), models: { decide: DEEPSEEK.name } },
    barriers: goal.allowPost ? READ_ONLY.filter((b) => b.method !== "POST") : READ_ONLY,
    errorText: [],
  };
  mkdirSync(dir, { recursive: true });
  writeFileSync(join(dir, "adapter.json"), JSON.stringify(adapter, null, 2));
  const cliArgs = [join(cliDir, "Creatura.Cli.dll"), "ux", "run", "--adapter", join(dir, "adapter.json"), "--task", goal.id, "--persona", "customer",
    "--env", "desktop", "--seat", `model:${DEEPSEEK.name}`, "--ticks", String(goal.ticks ?? 8), "--barriers", adapter.barriers.map((b) => b.id).join("+") || "none",
    "--log", join(dir, "calls.jsonl"), "--record", join(dir, "record"), "--out", join(dir, "cell"), ...(browser ? ["--browser", browser] : [])];
  const r = spawnSync("dotnet", cliArgs, { encoding: "utf8", timeout: CELL_TIMEOUT_MS, cwd: dir, env: process.env, maxBuffer: 64 * 1024 * 1024 });
  writeFileSync(join(dir, "run.log"), `${r.stdout ?? ""}\n${r.stderr ?? ""}`);
  // What the persona spent, from its own call log; a cell that ran with no readable log is charged its whole cap.
  let p = 0, c = 0, n = 0;
  const log = join(dir, "calls.jsonl");
  if (existsSync(log)) for (const line of readFileSync(log, "utf8").split("\n").filter(Boolean)) {
    try { const j = JSON.parse(line); p += j.PromptTokens ?? 0; c += j.CompletionTokens ?? 0; n++; } catch { /* a torn last line */ }
  }
  if (n > 0) { charge(DEEPSEEK, p, c); spend.byModel[DEEPSEEK.label].calls += n - 1; spend.calls += n - 1; }
  else if (r.status !== 0 || r.error) { /* nothing ran: nothing spent */ }
  else { spend.usd += personaCap; }
  return { status: r.status, error: r.error ? String(r.error.message ?? r.error) : null, personaTokens: { prompt: p, completion: c, calls: n } };
}

function readRecord(dir) {
  const find = (d) => { for (const e of readdirSync(d)) { const f = join(d, e); if (statSync(f).isDirectory()) { const x = find(f); if (x) return x; } else if (e === "replay.jsonl") return f; } return null; };
  const recRoot = join(dir, "record");
  const file = existsSync(recRoot) ? find(recRoot) : null;
  if (!file) return null;
  const lines = readFileSync(file, "utf8").split("\n").filter(Boolean).map((l) => { try { return JSON.parse(l); } catch { return null; } }).filter(Boolean);
  return { dir: dirname(file), frames: lines.filter((l) => l.type === "frame"), ticks: lines.filter((l) => l.type === "tick" && l.action), end: lines.find((l) => l.type === "end") };
}

// ---- the judges ----------------------------------------------------------------------------------------------------
const JUDGE_SYSTEM = `You are an independent judge of whether a customer's request works on a staging website.
A person (a test persona driven by a model) used the site in a real browser. You get the customer's request, the pass
criteria, everything the persona did, the text of the screens it saw, and screenshots.
Judge as the customer would, only from this evidence. What anyone claims about the code does not count; the persona's
own opinion that it is done does not count either. If the evidence shows the criteria met: pass. If it shows them not
met (an error, a wall, the thing is missing where it should be): fail. If the persona never reached the right place, or
the evidence cannot settle it: unclear.
Answer JSON only: {"verdict": "pass" | "fail" | "unclear", "why": "<one or two short sentences, naming what was seen>", "frame": <the frame number that best shows it>}`;

function evidence(goal, rec) {
  const frames = rec.frames;
  const list = frames.map((f) => `frame ${f.frame}: ${f.screen?.url ?? "?"} — "${(f.screen?.title ?? "").slice(0, 80)}"`).join("\n");
  const steps = rec.ticks.map((t) => {
    const a = t.action ?? {};
    const what = [a.kind ?? a.tool, a.name ? `"${String(a.name).slice(0, 60)}"` : "", a.content ? `typed "${String(a.content).slice(0, 40)}"` : ""].filter(Boolean).join(" ");
    return `tick ${t.tick} (saw frame ${t.saw}, led to frame ${t.now}): ${what}; persona: ${String(t.answer ?? "").slice(0, 200)}; outcome: ${String(t.outcome?.observation ?? "").slice(0, 160)}`;
  }).join("\n");
  const distinct = [];
  for (const f of [...frames].reverse()) { const key = `${f.screen?.url}|${(f.screen?.text ?? "").slice(0, 300)}`; if (!distinct.some((d) => d.key === key)) distinct.push({ key, f }); if (distinct.length >= 4) break; }
  const texts = distinct.reverse().map(({ f }) => `--- frame ${f.frame} (${f.screen?.url}) ---\n${String(f.screen?.text ?? "").slice(0, 2500)}`).join("\n");
  return `Project: ${goal.project}. Customer: ${goal.customer}.
The customer's request: ${goal.request}
What the persona was asked to do: ${goal.task}
Pass criteria: ${goal.pass}
Staging URL: ${goal.url}

Screens seen, in order:
${list}

What the persona did:
${steps || "(no steps)"}

Text of the last distinct screens:
${texts}`;
}

function pickImages(rec) {
  // the last frame, and the last frame of a different page before it: what the persona ended on and where it came from
  const withImg = rec.frames.filter((f) => f.image && existsSync(join(rec.dir, f.image)));
  if (withImg.length === 0) return [];
  const last = withImg[withImg.length - 1];
  const other = [...withImg].reverse().find((f) => f.screen?.url !== last.screen?.url);
  return [...(other ? [other] : []), last];
}

async function ask(m, text, images, rec) {
  const promptEstimate = Math.ceil((JUDGE_SYSTEM.length + text.length) / 3) + images.length * IMAGE_TOKENS;
  const quote = priceOf(m, promptEstimate, JUDGE_MAX_TOKENS);
  if (quote > left()) { spend.capped = true; return { verdict: "unclear", why: `not asked: the call could cost up to $${quote.toFixed(4)} and $${Math.max(0, left()).toFixed(4)} was left under the cap`, capped: true }; }
  const content = [{ type: "text", text }, ...images.map((f) => ({ type: "image_url", image_url: { url: `data:image/jpeg;base64,${readFileSync(join(rec.dir, f.image)).toString("base64")}` } }))];
  const body = { model: m.model, max_tokens: JUDGE_MAX_TOKENS, messages: [{ role: "system", content: JUDGE_SYSTEM }, { role: "user", content }], response_format: { type: "json_object" }, ...m.extra };
  try {
    const res = await fetch(`${m.url}/v1/chat/completions`, {
      method: "POST", headers: { "Content-Type": "application/json", Authorization: `Bearer ${m.key}` }, body: JSON.stringify(body), signal: AbortSignal.timeout(120000),
    });
    const j = await res.json().catch(() => ({}));
    if (j.usage) charge(m, j.usage.prompt_tokens ?? 0, j.usage.completion_tokens ?? 0);
    else if (res.ok) spend.usd += quote;   // an answer with no usage is charged its quote
    if (!res.ok) return { verdict: "unclear", why: `the judge's call failed: HTTP ${res.status} ${String(j.error?.message ?? "").slice(0, 120)}` };
    const textOut = j.choices?.[0]?.message?.content ?? "";
    const parsed = JSON.parse(textOut.slice(textOut.indexOf("{"), textOut.lastIndexOf("}") + 1));
    const verdict = ["pass", "fail", "unclear"].includes(parsed.verdict) ? parsed.verdict : "unclear";
    return { verdict, why: String(parsed.why ?? "").slice(0, 400), frame: Number.isInteger(parsed.frame) ? parsed.frame : null, tokens: j.usage };
  } catch (e) {
    return { verdict: "unclear", why: `the judge's call failed: ${String(e.message ?? e).slice(0, 160)}` };
  }
}

// ---- the run -------------------------------------------------------------------------------------------------------
const goalsDoc = JSON.parse(readFileSync(goalsFile, "utf8"));
const goals = goalsDoc.goals.filter((g) => only.length === 0 || only.includes(g.id));
mkdirSync(join(out, "shots"), { recursive: true });
writeCatalog();
const t0 = Date.now();
const rows = [];

for (const goal of goals) {
  const row = { id: goal.id, project: goal.project, customer: goal.customer, request: goal.request, url: goal.url, verdicts: [], result: null, why: "", screenshot: null };
  rows.push(row);
  if (goal.needs) {
    const file = goal.accountFile?.replace(/^~/, homedir());
    const have = file && existsSync(file);
    row.result = goal.needs === "owner-session" ? "needs owner session" : "needs a test account";
    row.why = have ? `${goal.note ?? ""} (the account file is present, but this judge does not sign in or publish yet)`.trim() : (goal.note ?? "");
    continue;
  }
  // Fail closed: a goal starts only if its persona's cap and every judge's worst case still fit under the run's cap.
  const judgeReserve = JUDGES.reduce((s, m) => s + priceOf(m, 9000 + 2 * IMAGE_TOKENS, JUDGE_MAX_TOKENS), 0);
  const personaCap = Math.min(PERSONA_CAP_PER_GOAL, left() - judgeReserve);
  if (personaCap < 0.005) { spend.capped = true; row.result = "not run: spend cap"; row.why = `$${Math.max(0, left()).toFixed(4)} left of $${CAP.toFixed(2)}`; continue; }
  const dir = join(out, goal.id);
  process.stderr.write(`staging-judge: ${goal.id} …\n`);
  const cell = runCell(goal, dir, personaCap);
  row.personaTokens = cell.personaTokens;
  const rec = readRecord(dir);
  if (!rec || rec.frames.length === 0) {
    const tail = existsSync(join(dir, "run.log")) ? readFileSync(join(dir, "run.log"), "utf8").trim().split("\n").filter((l) => l.trim()).slice(-2).join(" | ") : "";
    row.result = "unclear"; row.why = `the browser recorded nothing (${cell.error ?? `exit ${cell.status}`}): ${tail.slice(0, 240)}`;
    continue;
  }
  const text = evidence(goal, rec);
  const images = pickImages(rec);
  for (const m of JUDGES) {
    const v = await ask(m, text, images, rec);
    const f = rec.frames.find((x) => x.frame === v.frame && x.image) ?? images[images.length - 1];
    let shot = null;
    if (f?.image) { shot = join("shots", `${goal.id}-f${f.frame}.jpg`); copyFileSync(join(rec.dir, f.image), join(out, shot)); }
    row.verdicts.push({ judge: m.label, verdict: v.verdict, why: v.why, screenshot: shot });
  }
  const all = row.verdicts.map((v) => v.verdict);
  row.result = all.every((v) => v === "pass") ? (JUDGES.length === 1 ? "pass (single judge)" : "pass")
    : all.includes("fail") && !all.includes("pass") ? "fail" : "unclear";
  if (all.includes("pass") && all.includes("fail")) row.why = "the judges disagree";
  row.screenshot = row.verdicts.find((v) => v.screenshot)?.screenshot ?? null;
  row.frames = rec.frames.length; row.ticks = rec.ticks.length;
}

// ---- the board -----------------------------------------------------------------------------------------------------
const passed = rows.filter((r) => r.result?.startsWith("pass")).length;
const total = rows.length;
const counts = (k) => rows.filter((r) => r.result === k || r.result?.startsWith(k)).length;
const board = {
  at: new Date().toISOString(), minutes: Math.round((Date.now() - t0) / 600) / 100, goalsFile: relative(ROOT, goalsFile),
  judges: JUDGES.map((m) => m.label), singleJudge: JUDGES.length === 1, persona: DEEPSEEK.label,
  passed, total, failed: counts("fail"), unclear: counts("unclear"), needsAccess: counts("needs"), notRun: counts("not run"),
  spend: { usd: Number(spend.usd.toFixed(4)), cap: CAP, capped: spend.capped, promptTokens: spend.prompt, completionTokens: spend.completion, calls: spend.calls, byModel: spend.byModel, prices: JUDGES.map((m) => ({ model: m.label, inPerM: m.inPerM, outPerM: m.outPerM })) },
  skipped: goalsDoc.skipped ?? [], goals: rows,
};
writeFileSync(join(out, "board.json"), JSON.stringify(board, null, 2));

const cell = (s) => String(s ?? "").replace(/\|/g, "\\|").replace(/\n/g, " ");
const md = [];
md.push(`# Staging progress — ${board.at.slice(0, 16).replace("T", " ")} UTC`, "");
md.push(`**Passed on staging: ${passed} of ${total}.** Failed ${board.failed}, unclear ${board.unclear}, needs access ${board.needsAccess}${board.notRun ? `, not run (cap) ${board.notRun}` : ""}.`, "");
md.push(`Persona: ${DEEPSEEK.label} in a real browser (Creatura web world, read-only: POST/PUT/PATCH/DELETE blocked). Judges: ${JUDGES.map((m) => m.label).join(" + ")}${JUDGES.length === 1 ? " — **single judge**: a pass is not confirmed by a second model" : ""}.`, "");
md.push("| Goal | Project (customer) | Result | " + JUDGES.map((m) => m.label).join(" | ") + " | Screenshot |");
md.push("|---|---|---|" + JUDGES.map(() => "---|").join("") + "---|");
for (const r of rows) {
  const vs = JUDGES.map((m) => { const v = r.verdicts.find((x) => x.judge === m.label); return v ? `**${v.verdict}** — ${cell(v.why)}` : cell(r.why) || "—"; });
  md.push(`| ${cell(r.request)} | ${cell(r.project)} (${cell(r.customer)}) | **${cell(r.result)}** | ${vs.join(" | ")} | ${r.screenshot ? `[${r.screenshot.split("/").pop()}](${r.screenshot})` : "—"} |`);
}
md.push("", `Spend: $${board.spend.usd.toFixed(4)} of a $${CAP.toFixed(2)} cap${spend.capped ? " — **CAP REACHED, the run stopped early**" : ""}; ${spend.prompt.toLocaleString("en")} prompt + ${spend.completion.toLocaleString("en")} completion tokens in ${spend.calls} calls (prices set high on purpose).`);
if (board.skipped.length) md.push("", "Not on the board: " + board.skipped.map((s) => `${s.project} (${s.why})`).join("; "));
md.push("", "A pass means the judges saw it work in the browser on staging. Merged code and agents' reports do not count.");
writeFileSync(join(out, "board.md"), md.join("\n") + "\n");

const summary = `staging-judge: passed on staging ${passed} of ${total} (fail ${board.failed}, unclear ${board.unclear}, needs access ${board.needsAccess}${board.notRun ? `, not run ${board.notRun}` : ""}); $${board.spend.usd.toFixed(3)} of $${CAP.toFixed(2)}, ${spend.prompt + spend.completion} tokens; ${JUDGES.length === 1 ? "single judge" : "two judges"}; ${relative(ROOT, out)}/board.md`;
console.log(summary);

if (!flag("--no-log")) {
  const detail = rows.map((r) => `- ${r.id}: ${r.result}${r.verdicts.length ? " — " + r.verdicts.map((v) => `${v.judge}: ${v.verdict} (${v.why})`).join("; ") : r.why ? " — " + r.why : ""}`).join("\n");
  try {
    execFileSync("python3", [join(ROOT, "tools", "xlog.py"), "add", "--step", "SJ", "--kind", "check",
      "--title", `Staging progress judge: passed on staging ${passed} of ${total}`,
      "--cmd", `node experiments/staging-judge/judge.mjs --cap ${CAP}`,
      "--result", `${summary}\n\n${detail}`], { cwd: ROOT, stdio: ["ignore", "ignore", "inherit"] });
  } catch (e) { console.error(`staging-judge: xlog failed: ${e.message}`); }
}
process.exit(spend.capped ? 3 : 0);
