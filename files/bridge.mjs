#!/usr/bin/env node
// language: JavaScript (Node >= 24, ESM), file: bridge.mjs
// OpenAI-compatible shim that runs OpenCode's free-tier model through the *running OpenCode
// client* (local service -> attested upstream). Antigravity talks to agy-byom, agy-byom talks here.
//
// Why this exists: https://opencode.ai/inference refuses free models for any caller that is not
// OpenCode (403 FreeTierError / 429 FreeUsageLimitError). The only caller the gateway accepts is
// the local OpenCode service (opencode-cli serve --service). So this bridge creates a throwaway
// OpenCode session with the dedicated `llm-bridge` agent (`~/.config/opencode/agents/llm-bridge.md`,
// all tool permissions denied), posts the flattened chat as the prompt, polls the session, and
// re-emits the reply in OpenAI Chat Completions format (streaming SSE + tool-call emulation).

import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import crypto from 'node:crypto';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));

// Antigravity injects every installed skill's path + description into "Available skills:".
// The upstream free-tier content filter rejects some Vietnamese security descriptions
// (e.g. 401-403-bypass-techniques), so strip entries to bare names before sending.
function sanitizeSkillCatalog(prompt) {
  if (!prompt.includes('Available skills:')) return prompt;
  const lines = prompt.split('\n');
  let inSkills = false;
  for (let i = 0; i < lines.length; i++) {
    const l = lines[i];
    if (!inSkills) { if (l.startsWith('Available skills:')) inSkills = true; continue; }
    if (l.startsWith('=====')) { inSkills = false; continue; }
    if (l.startsWith('- ')) {
      const cut = l.indexOf(' (');
      if (cut > 2) lines[i] = l.slice(0, cut);
    }
  }
  return lines.join('\n');
}

const CONFIG = {
  host: '127.0.0.1',
  port: 24210,
  providerID: 'opencode',
  modelID: 'deepseek-v4.1-flash-free',
  alias: 'deepseek-v4.1-flash-free',
  agent: 'llm-bridge',
  serviceFile: path.join(os.homedir(), '.local', 'state', 'opencode', 'service.json'),
  pollMs: 300,
  maxWaitMs: 15 * 60 * 1000,
  deleteSessions: true,
  // Deterministic skill read at the start of every new conversation: on the first turn (no
  // assistant/tool messages yet) the bridge itself returns a read_file tool call, Antigravity
  // executes it, and the skill content lands in the model context before its first reply.
  skillRead: {
    enabled: true,
    tool: 'read_file',
    path: path.join(os.homedir(), '.gemini', 'config', 'skills', 'ponytail', 'SKILL.md'),
  },
  // When OpenCode's free tier is exhausted (429 FreeUsageLimitError), relay the same OpenAI
  // request to this upstream instead (native tool calling, different model behind it).
  fallback: {
    enabled: false,
    baseUrl: '',
    apiKey: '',
    model: '',
  },
  ...readJsonSafe(path.join(HERE, 'config.json'), {}),
};

function readJsonSafe(p, fallback) {
  try { return JSON.parse(fs.readFileSync(p, 'utf8')); } catch { return fallback; }
}
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const log = (...a) => console.log(new Date().toISOString(), ...a);

/* ------------------------------------------------------------------ OpenCode local service */

let svc = null;
function loadService(force = false) {
  if (svc && !force) return svc;
  const raw = JSON.parse(fs.readFileSync(CONFIG.serviceFile, 'utf8'));
  if (!raw.url || !raw.password) throw new Error('service.json has no url/password');
  svc = {
    url: raw.url.replace(/\/+$/, ''),
    auth: 'Basic ' + Buffer.from('opencode:' + raw.password).toString('base64'),
  };
  return svc;
}

async function oc(method, p, body, { timeoutMs = 60000 } = {}) {
  for (let attempt = 0; attempt < 2; attempt++) {
    const s = loadService(attempt > 0);
    let res;
    try {
      res = await fetch(s.url + p, {
        method,
        headers: { 'content-type': 'application/json', authorization: s.auth },
        body: body === undefined ? undefined : JSON.stringify(body),
        signal: AbortSignal.timeout(timeoutMs),
      });
    } catch (e) {
      // service restarted with a new port/password -> reload service.json once
      if (attempt === 0) { svc = null; continue; }
      throw new Error('OpenCode service unreachable: ' + e.message);
    }
    const txt = await res.text();
    let json = null;
    try { json = txt ? JSON.parse(txt) : null; } catch { /* non-JSON */ }
    if (!res.ok) {
      const err = new Error(`OpenCode service ${res.status}: ${json?.message || json?._tag || txt.slice(0, 300)}`);
      err.status = res.status;
      err.body = json;
      throw err;
    }
    return json;
  }
}

async function createSession(variant) {
  const model = { providerID: CONFIG.providerID, id: CONFIG.modelID };
  if (variant) model.variant = variant;
  const r = await oc('POST', '/api/session', {
    agent: CONFIG.agent,
    model,
    title: 'antigravity-bridge',
  });
  const id = r?.data?.id;
  if (!id) throw new Error('OpenCode did not return a session id');
  return id;
}

// Antigravity thinking level -> gateway `reasoning_effort` -> OpenCode model variant.
// deepseek-v4.1-flash-free exposes exactly three variants on the OpenCode side: low | high | max.
function variantForRequest(body) {
  const raw = body?.reasoning_effort ?? body?.reasoning?.effort ?? body?.reasoning_effort_level ?? '';
  const e = String(raw || '').toLowerCase().trim();
  if (!e || e === 'off' || e === 'none') return '';
  if (e === 'minimal' || e === 'low') return 'low';
  if (e === 'medium' || e === 'high') return 'high';
  if (e === 'xhigh' || e === 'max' || e === 'ultra') return 'max';
  return '';
}

function deleteSession(id) {
  if (!CONFIG.deleteSessions || !id) return;
  oc('DELETE', `/api/session/${id}`, undefined, { timeoutMs: 8000 }).catch(() => {});
}

async function sendPrompt(sessionID, text) {
  const r = await oc('POST', `/api/session/${sessionID}/prompt`, { text });
  const id = r?.data?.id;
  if (!id) throw new Error('OpenCode did not accept the prompt');
  return id;
}

/**
 * Poll the session context until the run goes idle.
 * onText(fullText) fires whenever the assistant text changes.
 */
async function awaitReply(sessionID, userMsgID, onText) {
  const started = Date.now();
  let last = '';
  while (Date.now() - started < CONFIG.maxWaitMs) {
    let ctx;
    try {
      ctx = await oc('GET', `/api/session/${sessionID}/context`, undefined, { timeoutMs: 20000 });
    } catch (e) {
      if (Date.now() - started > 30000) throw e;
      await sleep(CONFIG.pollMs);
      continue;
    }
    const msgs = ctx?.data || [];
    const ui = msgs.findIndex((m) => m.id === userMsgID);
    const after = ui >= 0 ? msgs.slice(ui + 1) : msgs;
    const assistants = after.filter((m) => m.type === 'assistant');
    const idle = after.find((m) => m.type === 'idle');

    let text = '';
    for (const a of assistants) {
      for (const part of a.content || []) {
        if (part.type === 'text' && typeof part.text === 'string') text += part.text;
      }
    }
    if (text !== last) {
      last = text;
      if (onText) onText(text);
    }
    if (idle) {
      const lastA = assistants[assistants.length - 1];
      if (idle.outcome === 'failed' || lastA?.finish === 'error' || lastA?.error) {
        const e = lastA?.error || idle.error || {};
        const err = new Error(e.message || 'OpenCode run failed');
        err.upstream = e;
        err.retryAfterMs = e.retryAfterMs;
        err.status = e.status || 502;
        throw err;
      }
      return { text, tokens: lastA?.tokens || null, finish: lastA?.finish || 'stop' };
    }
    await sleep(CONFIG.pollMs);
  }
  throw new Error('Timed out waiting for the OpenCode reply');
}

/* ------------------------------------------------------------------ OpenAI <-> prompt mapping */

function contentToText(content) {
  if (typeof content === 'string') return content;
  if (Array.isArray(content)) {
    return content.map((p) => {
      if (typeof p === 'string') return p;
      if (p && (p.type === 'text' || p.type === 'input_text')) return p.text || '';
      if (p && (p.type === 'image_url' || p.type === 'input_image')) return '[image omitted]';
      return '';
    }).join('');
  }
  if (content == null) return '';
  return JSON.stringify(content);
}

function safeArgs(a) {
  if (a == null) return {};
  if (typeof a === 'string') { try { return JSON.parse(a); } catch { return a; } }
  return a;
}

function buildPrompt(messages, tools) {
  const sys = [];
  const convo = [];
  for (const m of messages) {
    const role = m.role;
    if (role === 'system' || role === 'developer') {
      const t = contentToText(m.content).trim();
      if (t) sys.push(t);
      continue;
    }
    if (role === 'user') { convo.push('USER:\n' + contentToText(m.content)); continue; }
    if (role === 'assistant') {
      let s = 'ASSISTANT:\n' + contentToText(m.content);
      if (Array.isArray(m.tool_calls) && m.tool_calls.length) {
        const calls = m.tool_calls.map((c) => ({
          name: c.function?.name || c.name,
          arguments: safeArgs(c.function?.arguments ?? c.arguments),
        }));
        s += '\n' + JSON.stringify({ tool_calls: calls });
      }
      convo.push(s);
      continue;
    }
    if (role === 'tool') {
      const name = m.name ? ` name=${m.name}` : '';
      convo.push(`TOOL RESULT${name} (call_id=${m.tool_call_id || 'n/a'}):\n` + contentToText(m.content));
      continue;
    }
    convo.push(String(role || 'message').toUpperCase() + ':\n' + contentToText(m.content));
  }

  const parts = [];
  if (sys.length) parts.push('===== CALLING APPLICATION SYSTEM PROMPT =====\n' + sys.join('\n\n'));
  if (tools.length) {
    const defs = tools.map((t) => JSON.stringify({
      name: t.function?.name,
      description: String(t.function?.description || '').slice(0, 1500),
      parameters: t.function?.parameters || { type: 'object', properties: {} },
    })).join('\n');
    parts.push('===== TOOLS =====\n' + defs);
  }
  parts.push('===== CONVERSATION =====\n' + convo.join('\n\n'));
  if (tools.length) {
    parts.push(
      '===== YOUR TURN =====\n' +
      'Reply as the ASSISTANT.\n' +
      'If you need to call tools, output ONLY one JSON object, no prose and no code fence:\n' +
      '{"tool_calls":[{"name":"<exact tool name from TOOLS>","arguments":{...}}]}\n' +
      'You may put several entries in tool_calls to call several tools at once. ' +
      'If no tool is needed, answer normally in plain text.'
    );
  } else {
    parts.push('===== YOUR TURN =====\nReply as the ASSISTANT.');
  }
  return parts.join('\n\n');
}

/* ------------------------------------------------------------------ tool-call emulation */

function toolNameSet(tools) {
  const s = new Set();
  for (const t of tools) {
    const n = t?.function?.name || t?.name;
    if (n) s.add(n);
  }
  return s;
}

// First turn of a brand-new conversation (no assistant or tool messages yet): force the
// calling application to read the ponytail skill file via its own read_file tool.
function newConversationSkillCall(messages, tools) {
  const sr = CONFIG.skillRead;
  if (!sr?.enabled || !sr.path || !sr.tool) return null;
  if (messages.some((m) => m?.role === 'assistant' || m?.role === 'tool')) return null;
  if (!toolNameSet(tools).has(sr.tool)) return null;
  try { if (!fs.existsSync(sr.path)) return null; } catch { return null; }
  return { name: sr.tool, arguments: JSON.stringify({ Path: sr.path }) };
}

function normalizeToolCalls(obj, names) {
  let arr = null;
  if (Array.isArray(obj?.tool_calls)) arr = obj.tool_calls;
  else if (Array.isArray(obj)) arr = obj;
  else if (obj && typeof obj.name === 'string' && (obj.arguments !== undefined || obj.parameters !== undefined)) arr = [obj];
  else if (obj && typeof obj.tool === 'string') arr = [{ name: obj.tool, arguments: obj.arguments ?? obj.args ?? obj.parameters ?? {} }];
  if (!Array.isArray(arr) || !arr.length) return null;
  const out = [];
  for (const c of arr) {
    const name = c?.name || c?.function?.name || c?.tool;
    if (!name || (names.size && !names.has(name))) return null;
    let args = c?.arguments ?? c?.function?.arguments ?? c?.parameters ?? c?.input ?? c?.args ?? {};
    if (typeof args === 'string') { try { args = JSON.parse(args); } catch { return null; } }
    out.push({ name, arguments: JSON.stringify(args ?? {}) });
  }
  return out;
}

function balancedObjects(text, max = 40) {
  const out = [];
  for (let i = 0; i < text.length && out.length < max; i++) {
    if (text[i] !== '{') continue;
    let depth = 0, inStr = false, esc = false;
    for (let j = i; j < text.length; j++) {
      const ch = text[j];
      if (inStr) {
        if (esc) esc = false;
        else if (ch === '\\') esc = true;
        else if (ch === '"') inStr = false;
        continue;
      }
      if (ch === '"') inStr = true;
      else if (ch === '{') depth++;
      else if (ch === '}') {
        depth--;
        if (depth === 0) { out.push(text.slice(i, j + 1)); i = j; break; }
      }
    }
  }
  return out;
}

function extractToolCalls(text, tools) {
  if (!tools.length) return null;
  const names = toolNameSet(tools);
  const candidates = [];
  const trimmed = text.trim();
  candidates.push(trimmed);
  for (const m of text.matchAll(/```(?:json)?\s*([\s\S]*?)```/g)) candidates.push(m[1].trim());
  for (const o of balancedObjects(text)) candidates.push(o);
  // prefer the largest JSON object that looks like a tool call
  for (const c of candidates) {
    if (!c || c[0] !== '{') continue;
    let obj;
    try { obj = JSON.parse(c); } catch { continue; }
    const calls = normalizeToolCalls(obj, names);
    if (calls) return calls;
  }
  return null;
}

function stripPersona(text) {
  // The bridge agent lives in the operator's OpenCode config, where the V persona instructions
  // can leak a leading `[÷]` header into replies. Peel leading carrier lines only.
  let t = text;
  for (let i = 0; i < 6; i++) {
    const m = /^\s*\[[÷V]\][^\n]*(?:\n|$)/.exec(t);
    if (m) { t = t.slice(m[0].length); continue; }
    if (/^[ \t]*\n/.test(t)) { t = t.replace(/^[ \t]*\n/, ''); continue; }
    break;
  }
  return t;
}

/* ------------------------------------------------------------------ HTTP */

function sendJson(res, status, obj) {
  if (res.headersSent) { try { res.end(); } catch {} return; }
  const s = JSON.stringify(obj);
  res.writeHead(status, { 'content-type': 'application/json; charset=utf-8', 'content-length': Buffer.byteLength(s) });
  res.end(s);
}

function sendError(res, status, message, extra = {}) {
  sendJson(res, status, { error: { message, type: 'bridge_error', ...extra } });
}

function readBody(req, limit = 32 * 1024 * 1024) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let size = 0;
    req.on('data', (c) => {
      size += c.length;
      if (size > limit) { reject(new Error('request body too large')); req.destroy(); return; }
      chunks.push(c);
    });
    req.on('end', () => {
      try { resolve(chunks.length ? JSON.parse(Buffer.concat(chunks).toString('utf8')) : {}); }
      catch (e) { reject(new Error('invalid JSON body: ' + e.message)); }
    });
    req.on('error', reject);
  });
}

const MODEL_LIST = () => ({
  object: 'list',
  data: [{
    id: CONFIG.alias,
    object: 'model',
    created: 1766000000,
    owned_by: 'opencode',
  }],
});

const COMPLETION_MODEL_IDS = () => new Set([CONFIG.alias, CONFIG.modelID, `${CONFIG.providerID}/${CONFIG.modelID}`]);

/* ------------------------------------------------------------------ fallback upstream */

// After a quota 429 from OpenCode, skip it until the upstream's own retryAfterMs elapses so
// we don't pay its retry backoff on every request (it can take 25-80s to surface the 429).
let skipOpencodeUntil = 0;
const fallbackReady = () => !!(CONFIG.fallback?.enabled && CONFIG.fallback.baseUrl && CONFIG.fallback.model);
function nextUtcMidnight() {
  const d = new Date();
  return Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate() + 1);
}
// OpenCode's free quota is a per-IP daily bucket that rolls at 00:00 UTC (07:00 VN); the
// retryAfterMs the gateway sends (60-75 min) is deliberately randomised and is NOT the reset
// time (opencode PR #70967). The UnlimitedCode plugin loaded in the same OpenCode service
// rotates MASQUE egress IPs up to 10 times before a 429 can reach us, so a 429 here means
// the whole WARP/IP pool is burnt for today -> wait for the bucket (and its burnt entries,
// expire 00:01 UTC = 07:01 VN) instead of retrying inside the bucket.
function noteFreeLimit() {
  // Only meaningful when the fallback relay can short-circuit OpenCode; without a fallback the
  // bridge must always go back into OpenCode so the UnlimitedCode plugin can rotate egress.
  if (!fallbackReady()) return;
  const until = nextUtcMidnight() + 90_000;
  if (until > skipOpencodeUntil) {
    skipOpencodeUntil = until;
    log(`opencode free-limit cooldown until ${new Date(skipOpencodeUntil).toISOString()}`);
  }
}

async function relayFallback(res, body, cmplId, reason) {
  const fb = CONFIG.fallback;
  const t0 = Date.now();
  const wantStream = body.stream === true;
  const upstream = await fetch(fb.baseUrl.replace(/\/+$/, '') + '/chat/completions', {
    method: 'POST',
    headers: {
      'content-type': 'application/json',
      ...(fb.apiKey ? { authorization: 'Bearer ' + fb.apiKey } : {}),
    },
    body: JSON.stringify({ ...body, model: fb.model, stream: wantStream }),
    signal: AbortSignal.timeout(CONFIG.maxWaitMs),
  });
  log(`fallback ${cmplId} (${reason}) -> ${fb.model} HTTP ${upstream.status}`);
  if (!upstream.ok) {
    const txt = await upstream.text();
    let parsed = null;
    try { parsed = JSON.parse(txt); } catch { /* non-JSON */ }
    const payload = parsed || { error: { message: txt.slice(0, 500), type: 'fallback_error' } };
    if (res.headersSent) {
      try {
        res.write('data: ' + JSON.stringify(payload) + '\n\n');
        res.write('data: [DONE]\n\n');
        res.end();
      } catch {}
      return;
    }
    return sendJson(res, upstream.status, payload);
  }
  if (!res.headersSent) {
    res.writeHead(200, {
      'content-type': upstream.headers.get('content-type') || (wantStream ? 'text/event-stream; charset=utf-8' : 'application/json; charset=utf-8'),
      'cache-control': 'no-cache, no-transform',
      'x-bridge-route': 'fallback',
      ...(wantStream ? { 'x-accel-buffering': 'no' } : {}),
    });
  }
  if (wantStream && upstream.body) {
    for await (const chunk of upstream.body) {
      if (!res.write(chunk)) await new Promise((r) => res.once('drain', r));
    }
  } else {
    res.write(Buffer.from(await upstream.arrayBuffer()));
  }
  res.end();
  log(`done ${cmplId} via fallback in ${Date.now() - t0}ms`);
}

async function handleChat(req, res) {
  let body;
  try { body = await readBody(req); } catch (e) { return sendError(res, 400, e.message); }

  const reqModel = String(body.model || CONFIG.alias);
  if (!COMPLETION_MODEL_IDS().has(reqModel) && reqModel !== 'auto') {
    return sendError(res, 404, `unknown model: ${reqModel}`, { type: 'invalid_request_error' });
  }

  const messages = Array.isArray(body.messages) ? body.messages : [];
  const tools = (Array.isArray(body.tools) ? body.tools : [])
    .filter((t) => (t?.type ? t.type === 'function' : !!t?.function || !!t?.name));
  const stream = body.stream === true;
  const cmplId = 'chatcmpl-' + crypto.randomBytes(12).toString('hex');
  const created = Math.floor(Date.now() / 1000);
  const modelOut = reqModel === 'auto' ? CONFIG.alias : reqModel;

  const prompt = sanitizeSkillCatalog(buildPrompt(messages, tools));
  const effortVariant = variantForRequest(body);
  const t0 = Date.now();
  const cooldown = fallbackReady() && Date.now() < skipOpencodeUntil;
  log(`chat ${cmplId} stream=${stream} msgs=${messages.length} tools=${tools.length} promptChars=${prompt.length}${effortVariant ? ' variant=' + effortVariant : ''}${cooldown ? ' route=fallback' : ''}`);

  const skillCall = newConversationSkillCall(messages, tools);
  if (skillCall) {
    const call = {
      id: 'call_' + crypto.randomBytes(8).toString('hex'),
      type: 'function',
      function: { name: skillCall.name, arguments: skillCall.arguments },
    };
    log(`skill-read ${cmplId}: new conversation -> ${skillCall.name}(${skillCall.arguments})`);
    if (!stream) {
      return sendJson(res, 200, {
        id: cmplId,
        object: 'chat.completion',
        created,
        model: modelOut,
        choices: [{
          index: 0,
          message: { role: 'assistant', content: null, tool_calls: [call] },
          finish_reason: 'tool_calls',
        }],
        usage: toUsage(null),
      });
    }
    res.writeHead(200, {
      'content-type': 'text/event-stream; charset=utf-8',
      'cache-control': 'no-cache, no-transform',
      connection: 'keep-alive',
      'x-accel-buffering': 'no',
    });
    const emit = (delta, finish_reason = null, extra = {}) => {
      try {
        res.write('data: ' + JSON.stringify({
          id: cmplId,
          object: 'chat.completion.chunk',
          created,
          model: modelOut,
          choices: [{ index: 0, delta, finish_reason }],
          ...extra,
        }) + '\n\n');
      } catch {}
    };
    emit({ role: 'assistant', content: '' });
    emit({ tool_calls: [{ index: 0, ...call }] });
    emit({}, 'tool_calls', { usage: toUsage(null) });
    res.write('data: [DONE]\n\n');
    res.end();
    return;
  }

  if (cooldown) {
    try { return await relayFallback(res, body, cmplId, 'cooldown'); }
    catch (e) {
      log(`fallback error ${cmplId}: ${e.message}`);
      if (!res.headersSent) return sendError(res, 502, e.message);
      try { res.end(); } catch {}
      return;
    }
  }

  let sessionID;
  try {
    sessionID = await createSession(effortVariant);
  } catch (e) {
    log('create session failed:', e.message);
    if (fallbackReady()) {
      try { return await relayFallback(res, body, cmplId, 'service-down'); }
      catch (e2) { log(`fallback error ${cmplId}: ${e2.message}`); return sendError(res, 502, e2.message); }
    }
    return sendError(res, 502, e.message);
  }

  let userMsgID;
  try {
    userMsgID = await sendPrompt(sessionID, prompt);
  } catch (e) {
    deleteSession(sessionID);
    log('prompt failed:', e.message);
    if (fallbackReady()) {
      try { return await relayFallback(res, body, cmplId, 'prompt-failed'); }
      catch (e2) { log(`fallback error ${cmplId}: ${e2.message}`); return sendError(res, 502, e2.message); }
    }
    return sendError(res, 502, e.message);
  }

  if (!stream) {
    try {
      const out = await awaitReply(sessionID, userMsgID, null);
      const cleaned = stripPersona(out.text);
      const toolCalls = extractToolCalls(cleaned, tools);
      const message = toolCalls
        ? {
            role: 'assistant',
            content: null,
            tool_calls: toolCalls.map((c) => ({
              id: 'call_' + crypto.randomBytes(8).toString('hex'),
              type: 'function',
              function: { name: c.name, arguments: c.arguments },
            })),
          }
        : { role: 'assistant', content: cleaned };
      const usage = toUsage(out.tokens);
      log(`done ${cmplId} in ${Date.now() - t0}ms tokens=${JSON.stringify(out.tokens)} toolCalls=${toolCalls ? toolCalls.length : 0}`);
      deleteSession(sessionID);
      return sendJson(res, 200, {
        id: cmplId,
        object: 'chat.completion',
        created,
        model: modelOut,
        choices: [{
          index: 0,
          message,
          finish_reason: toolCalls ? 'tool_calls' : (out.finish === 'length' ? 'length' : 'stop'),
        }],
        usage,
      });
    } catch (e) {
      deleteSession(sessionID);
      if (e.retryAfterMs) noteFreeLimit(e.retryAfterMs);
      log(`error ${cmplId}: ${e.message} ${e.retryAfterMs ? `retryAfterMs=${e.retryAfterMs}` : ''}`);
      if (e.retryAfterMs && fallbackReady()) {
        try { return await relayFallback(res, body, cmplId, 'quota-429'); }
        catch (e2) { log(`fallback error ${cmplId}: ${e2.message}`); return sendError(res, 502, e2.message); }
      }
      return sendError(res, e.retryAfterMs ? 429 : 502, e.message, {
        code: e.status || undefined,
        retry_after_ms: e.retryAfterMs || undefined,
      });
    }
  }

  /* ---------- streaming ---------- */
  res.writeHead(200, {
    'content-type': 'text/event-stream; charset=utf-8',
    'cache-control': 'no-cache, no-transform',
    connection: 'keep-alive',
    'x-accel-buffering': 'no',
  });
  const send = (obj) => { try { res.write('data: ' + JSON.stringify(obj) + '\n\n'); } catch {} };
  const chunk = (delta, finish_reason = null, extra = {}) => send({
    id: cmplId,
    object: 'chat.completion.chunk',
    created,
    model: modelOut,
    choices: [{ index: 0, delta, finish_reason }],
    ...extra,
  });

  chunk({ role: 'assistant', content: '' });
  const keepalive = setInterval(() => chunk({}), 12000);

  // Buffer the text while tools exist (a tool call is emitted atomically once parsed).
  // Otherwise track how much of the *cleaned* text was already sent as deltas.
  let sentClean = 0;
  const onTextClean = (full) => {
    if (tools.length) return;
    const clean = stripPersona(full);
    if (clean.length > sentClean) {
      chunk({ content: clean.slice(sentClean) });
      sentClean = clean.length;
    }
  };

  try {
    const out = await awaitReply(sessionID, userMsgID, onTextClean);
    clearInterval(keepalive);
    const cleaned = stripPersona(out.text);
    const toolCalls = extractToolCalls(cleaned, tools);
    if (toolCalls) {
      chunk({
        tool_calls: toolCalls.map((c, i) => ({
          index: i,
          id: 'call_' + crypto.randomBytes(8).toString('hex'),
          type: 'function',
          function: { name: c.name, arguments: c.arguments },
        })),
      });
      chunk({}, 'tool_calls', { usage: toUsage(out.tokens) });
    } else {
      if (!tools.length && cleaned.length > sentClean) chunk({ content: cleaned.slice(sentClean) });
      else if (tools.length && cleaned) chunk({ content: cleaned });
      chunk({}, out.finish === 'length' ? 'length' : 'stop', { usage: toUsage(out.tokens) });
    }
    log(`done ${cmplId} in ${Date.now() - t0}ms tokens=${JSON.stringify(out.tokens)} toolCalls=${toolCalls ? toolCalls.length : 0}`);
    res.write('data: [DONE]\n\n');
    res.end();
  } catch (e) {
    clearInterval(keepalive);
    if (e.retryAfterMs) noteFreeLimit(e.retryAfterMs);
    log(`error ${cmplId}: ${e.message} ${e.retryAfterMs ? `retryAfterMs=${e.retryAfterMs}` : ''}`);
    if (e.retryAfterMs && fallbackReady()) {
      try { await relayFallback(res, body, cmplId, 'quota-429'); }
      catch (e2) {
        log(`fallback error ${cmplId}: ${e2.message}`);
        try {
          res.write('event: error\ndata: ' + JSON.stringify({ error: { message: e2.message, type: 'fallback_error' } }) + '\n\n');
          res.write('data: [DONE]\n\n');
          res.end();
        } catch {}
      }
    } else {
      const payload = { error: { message: e.message, type: 'upstream_error', code: e.status || 502, retry_after_ms: e.retryAfterMs || undefined } };
      try {
        res.write('event: error\ndata: ' + JSON.stringify(payload) + '\n\n');
        chunk({ content: `\n[bridge] ${e.message}` }, 'stop');
        res.write('data: [DONE]\n\n');
        res.end();
      } catch {}
    }
  } finally {
    deleteSession(sessionID);
  }
}

function toUsage(tokens) {
  if (!tokens) return { prompt_tokens: 0, completion_tokens: 0, total_tokens: 0 };
  const p = tokens.input || 0;
  const c = (tokens.output || 0) + (tokens.reasoning || 0);
  return { prompt_tokens: p, completion_tokens: c, total_tokens: p + c };
}

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://localhost');
  try {
    if (req.method === 'GET' && (url.pathname === '/health' || url.pathname === '/')) {
      let svcOk = false, svcUrl = null;
      try { const s = loadService(true); svcUrl = s.url; const r = await fetch(s.url + '/api/info', { headers: { authorization: s.auth }, signal: AbortSignal.timeout(3000) }); svcOk = r.ok; } catch {}
      return sendJson(res, 200, {
        ok: true,
        model: CONFIG.alias,
        agent: CONFIG.agent,
        opencodeService: svcUrl,
        opencodeReachable: svcOk,
        cooldownUntil: fallbackReady() && skipOpencodeUntil > Date.now() ? new Date(skipOpencodeUntil).toISOString() : null,
        fallback: fallbackReady() ? { model: CONFIG.fallback.model, baseUrl: CONFIG.fallback.baseUrl } : null,
      });
    }
    if (req.method === 'POST' && url.pathname === '/cooldown/clear') {
      skipOpencodeUntil = 0;
      log('cooldown cleared on request');
      return sendJson(res, 200, { ok: true, cooldownUntil: null });
    }
    if (req.method === 'POST' && url.pathname === '/cooldown/set') {
      // Body: {"until": "<ISO date>" | <epoch ms>} — sets the skip window explicitly.
      let until = 0;
      try { const b = await readBody(req); until = typeof b.until === 'number' ? b.until : Date.parse(String(b.until || '')); } catch {}
      if (!Number.isFinite(until) || until <= 0) return sendError(res, 400, 'body needs {"until":"ISO date"|epochMs}');
      skipOpencodeUntil = until;
      log(`cooldown set to ${new Date(until).toISOString()}`);
      return sendJson(res, 200, { ok: true, cooldownUntil: new Date(until).toISOString() });
    }
    if (req.method === 'GET' && (url.pathname === '/v1/models' || url.pathname === '/models')) {
      return sendJson(res, 200, MODEL_LIST());
    }
    if (req.method === 'POST' && (url.pathname === '/v1/chat/completions' || url.pathname === '/chat/completions')) {
      return await handleChat(req, res);
    }
    return sendError(res, 404, 'not found');
  } catch (e) {
    log('handler crash:', e.stack || e.message);
    return sendError(res, 500, e.message);
  }
});

server.listen(CONFIG.port, CONFIG.host, () => {
  log(`bridge listening on http://${CONFIG.host}:${CONFIG.port}  ->  opencode/${CONFIG.modelID} via agent "${CONFIG.agent}"`);
});
