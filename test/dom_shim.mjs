// A small DOM and page loader for running the lyn-java browser runtime in Node against a live server.
// Shared by the end-to-end tests: loadPage(baseUrl, path) fetches the page, runs its scripts and hydrates it.
import assert from 'node:assert/strict';
import vm from 'node:vm';

// Minimal standards-faithful DOM sufficient for runtime/lyn.js + blocks.js + server.js + live.js + call.js + nav.js
export class Node {
  static ELEMENT_NODE = 1;
  static TEXT_NODE = 3;
  static COMMENT_NODE = 8;
  static DOCUMENT_FRAGMENT_NODE = 11;
  constructor(nodeType, nodeName) {
    this.nodeType = nodeType;
    this.nodeName = nodeName;
    this.parentNode = null;
    this.childNodes = [];
  }
  get nextSibling() {
    if (!this.parentNode) return null;
    const i = this.parentNode.childNodes.indexOf(this);
    return i >= 0 && i + 1 < this.parentNode.childNodes.length ? this.parentNode.childNodes[i + 1] : null;
  }
  get previousSibling() {
    if (!this.parentNode) return null;
    const i = this.parentNode.childNodes.indexOf(this);
    return i > 0 ? this.parentNode.childNodes[i - 1] : null;
  }
  get parentElement() { return this.parentNode && this.parentNode.nodeType === 1 ? this.parentNode : null; }
  get firstChild() { return this.childNodes[0] || null; }
  get lastChild() { return this.childNodes[this.childNodes.length - 1] || null; }
  appendChild(child) { return this.insertBefore(child, null); }
  insertBefore(child, ref) {
    if (child.nodeType === 11) {
      for (const c of [...child.childNodes]) this.insertBefore(c, ref);
      return child;
    }
    if (child.parentNode) child.parentNode.removeChild(child);
    child.parentNode = this;
    const idx = ref ? this.childNodes.indexOf(ref) : -1;
    if (idx >= 0) this.childNodes.splice(idx, 0, child);
    else this.childNodes.push(child);
    return child;
  }
  removeChild(child) {
    const idx = this.childNodes.indexOf(child);
    if (idx >= 0) {
      this.childNodes.splice(idx, 1);
      child.parentNode = null;
    }
    return child;
  }
  replaceChild(child, old) {
    this.insertBefore(child, old);
    return this.removeChild(old);
  }
  remove() { if (this.parentNode) this.parentNode.removeChild(this); }
}

export class Text extends Node {
  constructor(data) { super(3, '#text'); this._data = String(data); }
  get nodeValue() { return this._data; }
  set nodeValue(v) { this._data = String(v); }
  get data() { return this._data; }
  set data(v) { this._data = String(v); }
  get textContent() { return this._data; }
  set textContent(v) { this._data = String(v); }
}

export class Comment extends Node {
  constructor(data) { super(8, '#comment'); this.data = String(data); }
  get nodeValue() { return this.data; }
}

export class DocumentFragment extends Node {
  constructor() { super(11, '#document-fragment'); }
}

export class Element extends Node {
  constructor(tag) {
    super(1, tag.toUpperCase());
    this.tagName = tag.toUpperCase();
    this._attrs = new Map();
    this._listeners = new Map();
    this.style = {};
    this.value = '';
    this.checked = false;
    this.disabled = false;
  }
  setAttribute(k, v) {
    const kl = k.toLowerCase();
    this._attrs.set(kl, String(v));
    if (kl === 'value') this.value = String(v);
  }
  getAttribute(k) { const kl = k.toLowerCase(); return this._attrs.has(kl) ? this._attrs.get(kl) : null; }
  hasAttribute(k) { return this._attrs.has(k.toLowerCase()); }
  removeAttribute(k) { this._attrs.delete(k.toLowerCase()); }
  get className() { return this.getAttribute('class') || ''; }
  set className(v) { this.setAttribute('class', v); }
  get dataset() {
    const self = this;
    return new Proxy({}, {
      get(_, prop) {
        const attr = 'data-' + String(prop).replace(/[A-Z]/g, m => '-' + m.toLowerCase());
        return self.getAttribute(attr) ?? undefined;
      }
    });
  }
  get textContent() {
    return this.childNodes.map(c => c.nodeType === 8 ? '' : c.textContent).join('');
  }
  set textContent(v) {
    this.childNodes = [];
    if (v !== '' && v != null) this.appendChild(new Text(v));
  }
  addEventListener(type, fn) {
    const k = type.toLowerCase();
    if (!this._listeners.has(k)) this._listeners.set(k, []);
    this._listeners.get(k).push(fn);
  }
  removeEventListener(type, fn) {
    const arr = this._listeners.get(type.toLowerCase());
    if (!arr) return;
    const i = arr.indexOf(fn);
    if (i >= 0) arr.splice(i, 1);
  }
  async dispatchEvent(ev) {
    ev.target = ev.target || this;
    ev.currentTarget = this;
    ev.preventDefault = ev.preventDefault || (() => { ev.defaultPrevented = true; });
    ev.stopPropagation = ev.stopPropagation || (() => {});
    const arr = this._listeners.get(ev.type.toLowerCase()) || [];
    for (const fn of [...arr]) {
      await fn.call(this, ev);
    }
  }
  matches(sel) {
    for (const part of sel.split(',')) {
      let s = part.trim();
      if (!s) continue;
      let ok = true;
      const tagM = s.match(/^([a-z0-9_-]+)/i);
      if (tagM) {
        if (this.tagName !== tagM[1].toUpperCase()) ok = false;
        s = s.slice(tagM[0].length);
      }
      const attrRe = /\[([a-z0-9_-]+)(?:=(?:"([^"]*)"|'([^']*)'))?\]/gi;
      let matchedLen = 0, m;
      while (ok && (m = attrRe.exec(s))) {
        matchedLen += m[0].length;
        const val = m[2] !== undefined ? m[2] : m[3];
        if (val !== undefined) {
          if (this.getAttribute(m[1]) !== val) ok = false;
        } else {
          if (!this.hasAttribute(m[1])) ok = false;
        }
      }
      if (ok && matchedLen === s.length) return true;
    }
    return false;
  }
  closest(sel) {
    let cur = this;
    while (cur && cur.nodeType === 1) {
      if (cur.matches(sel)) return cur;
      cur = cur.parentNode;
    }
    return null;
  }
  contains(node) {
    let cur = node;
    while (cur) {
      if (cur === this) return true;
      cur = cur.parentNode;
    }
    return false;
  }
  get attributes() {
    return Array.from(this._attrs.entries(), ([name, value]) => ({ name, value }));
  }
  get children() { return this.childNodes.filter(c => c.nodeType === 1); }
  querySelectorAll(sel) {
    const out = [];
    const walk = n => {
      for (const c of n.childNodes) {
        if (c.nodeType === 1) {
          if (c.matches(sel)) out.push(c);
          walk(c);
        }
      }
    };
    walk(this);
    return out;
  }
  querySelector(sel) { return this.querySelectorAll(sel)[0] || null; }
}

// Lightweight HTML parser building Element/Text/Comment tree from SSR HTML
export function parseHtml(html) {
  const root = new Element('document');
  const stack = [root];
  const voidTags = new Set(['meta','link','input','br','hr','img','area','base','col','embed','param','source','track','wbr']);
  let i = 0;
  while (i < html.length) {
    if (html.startsWith('<!DOCTYPE', i) || html.startsWith('<!doctype', i)) {
      const gt = html.indexOf('>', i);
      i = gt >= 0 ? gt + 1 : html.length;
      continue;
    }
    if (html.startsWith('<!--', i)) {
      const end = html.indexOf('-->', i + 4);
      const data = end >= 0 ? html.slice(i + 4, end) : '';
      stack[stack.length - 1].appendChild(new Comment(data));
      i = end >= 0 ? end + 3 : html.length;
      continue;
    }
    if (html[i] === '<') {
      if (html[i + 1] === '/') {
        const gt = html.indexOf('>', i);
        const closeTag = html.slice(i + 2, gt).trim().toUpperCase();
        while (stack.length > 1 && stack[stack.length - 1].tagName !== closeTag) stack.pop();
        if (stack.length > 1) stack.pop();
        i = gt + 1;
        continue;
      }
      const m = html.slice(i).match(/^<([a-zA-Z][a-zA-Z0-9-]*)/);
      if (m) {
        const tag = m[1];
        const el = new Element(tag);
        let j = i + m[0].length;
        let selfClose = false;
        while (j < html.length) {
          while (j < html.length && /\s/.test(html[j])) j++;
          if (html.startsWith('/>', j)) { selfClose = true; j += 2; break; }
          if (html[j] === '>') { j++; break; }
          const am = html.slice(j).match(/^([a-zA-Z0-9_:-]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+)))?/);
          if (!am) { j++; continue; }
          const val = am[2] ?? am[3] ?? am[4] ?? '';
          el.setAttribute(am[1], val.replace(/&quot;/g, '"').replace(/&amp;/g, '&').replace(/&lt;/g, '<').replace(/&gt;/g, '>'));
          j += am[0].length;
        }
        stack[stack.length - 1].appendChild(el);
        const tl = tag.toLowerCase();
        if (tl === 'script' || tl === 'style') {
          const closeRe = new RegExp('</' + tl + '\\s*>', 'i');
          const rest = html.slice(j);
          const cm = closeRe.exec(rest);
          const body = cm ? rest.slice(0, cm.index) : rest;
          if (body) el.appendChild(new Text(body));
          i = cm ? j + cm.index + cm[0].length : html.length;
          continue;
        }
        if (tl === 'textarea') { // its text is its value (the first line break isn't part of it)
          const end = html.slice(j).search(/<\/textarea\s*>/i);
          const text = html.slice(j, end < 0 ? html.length : j + end).replace(/^(?:\r\n?|\n)/, '')
            .replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&#0?39;/g, "'").replace(/&amp;/g, '&');
          if (text) el.appendChild(new Text(text));
          el.value = text;
          i = end < 0 ? html.length : html.indexOf('>', j + end) + 1;
          continue;
        }
        if (!selfClose && !voidTags.has(tl)) stack.push(el);
        i = j;
        continue;
      }
    }
    const nextLt = html.indexOf('<', i);
    const txt = nextLt >= 0 ? html.slice(i, nextLt) : html.slice(i);
    if (txt) stack[stack.length - 1].appendChild(new Text(txt));
    i = nextLt >= 0 ? nextLt : html.length;
  }
  return root;
}

/** Loads path from a running server into a fresh sandbox and hydrates it: { root, doc, sandbox, historyCalls }. */
export async function loadPage(baseUrl, path = '/') {
  const res = await fetch(baseUrl + path);
  assert.equal(res.status, 200);
  const html = await res.text();
  const root = parseHtml(html);

  const historyCalls = [];
  const doc = {
    title: '',
    documentElement: root.querySelector('html') || root,
    head: root.querySelector('head') || root,
    body: root.querySelector('body') || root,
    readyState: 'complete',
    querySelector: sel => root.querySelector(sel),
    querySelectorAll: sel => root.querySelectorAll(sel),
    createElement: tag => new Element(tag),
    createTextNode: txt => new Text(txt),
    createComment: data => new Comment(data),
    createDocumentFragment: () => new DocumentFragment(),
    createTreeWalker(node, whatToShow) {
      const list = [];
      const walk = n => {
        for (const c of n.childNodes) {
          if ((whatToShow === 128 && c.nodeType === 8) || (whatToShow === 0xFFFFFFFF)) list.push(c);
          walk(c);
        }
      };
      walk(node);
      let idx = -1;
      return {
        currentNode: node,
        nextNode() {
          idx++;
          if (idx >= list.length) return null;
          this.currentNode = list[idx];
          return this.currentNode;
        }
      };
    },
    addEventListener() {},
    dispatchEvent() {},
    CustomEvent: class CustomEvent { constructor(type, init = {}) { this.type = type; this.detail = init.detail; } },
  };

  const sandbox = {
    console, setTimeout, clearTimeout, setInterval, clearInterval, Promise, URL, URLSearchParams,
    queueMicrotask, Node, Element, Text, Comment, DocumentFragment,
    document: doc,
    NodeFilter: { SHOW_COMMENT: 128, SHOW_ALL: 0xFFFFFFFF },
    location: { pathname: new URL(path, baseUrl).pathname, search: new URL(path, baseUrl).search, hash: '', href: new URL(path, baseUrl).href, origin: baseUrl },
    history: {
      state: null,
      pushState(st, t, url) {
        this.state = st;
        if (url != null) {
          const u = new URL(String(url), baseUrl);
          historyCalls.push({ kind: 'push', url: u.pathname + u.search });
          sandbox.location.href = u.href;
          sandbox.location.pathname = u.pathname;
          sandbox.location.search = u.search;
        }
      },
      replaceState(st, t, url) {
        this.state = st;
        if (url != null) {
          const u = new URL(String(url), baseUrl);
          historyCalls.push({ kind: 'replace', url: u.pathname + u.search });
          sandbox.location.href = u.href;
          sandbox.location.pathname = u.pathname;
          sandbox.location.search = u.search;
        }
      }
    },
    addEventListener() {},
    dispatchEvent() {},
    CustomEvent: class CustomEvent { constructor(type, init = {}) { this.type = type; this.detail = init.detail; } },
    fetch: (u, opts) => fetch(u.startsWith('http') ? u : (baseUrl + u), opts),
    EventSource: class FakeEventSource { constructor() {} addEventListener() {} close() {} },
    requestAnimationFrame: fn => setTimeout(fn, 0),
  };
  sandbox.window = sandbox;
  sandbox.self = sandbox;
  sandbox.globalThis = sandbox;
  const ctx = vm.createContext(sandbox);

  // Execute external runtime scripts (except hmr.js which polls forever) then inline component scripts
  const scripts = root.querySelectorAll('script');
  for (const sc of scripts) {
    if (sc.getAttribute('type') === 'application/json') continue;
    const src = sc.getAttribute('src');
    if (src) {
      if (src.includes('/hmr.js')) continue;
      const jsRes = await fetch(baseUrl + src);
      assert.equal(jsRes.status, 200, 'Expected 200 for ' + src);
      vm.runInContext(await jsRes.text(), ctx, { filename: src });
    } else if (sc.textContent.trim()) {
      vm.runInContext(sc.textContent, ctx, { filename: 'inline.js' });
    }
  }

  // Trigger hydration
  assert.ok(sandbox.__lyn, '__lyn runtime must exist');
  if (typeof sandbox.__lyn.hydrate === 'function') sandbox.__lyn.hydrate();
  await new Promise(r => setTimeout(r, 40));

  return { root, doc, sandbox, historyCalls };
}

/** Lets scheduled renders and async handlers finish. */
export const settle = (ms = 40) => new Promise((r) => setTimeout(r, ms));

import fs from 'node:fs';
import nodePath from 'node:path';

/** Offline DOM creation for BrowserSession.cs (no live HTTP server needed). */
export function createDom(html, href = 'http://127.0.0.1/') {
  const root = parseHtml(html);
  const titleEl = root.querySelector('title');
  const u = new URL(href);
  const historyCalls = [];
  const doc = {
    readyState: 'complete',
    documentElement: root.querySelector('html') || root,
    head: root.querySelector('head') || root,
    body: root.querySelector('body') || root,
    get title() { return titleEl ? titleEl.textContent : ''; },
    set title(v) { if (titleEl) titleEl.textContent = String(v); },
    createElement(tag) { return new Element(tag); },
    createElementNS(ns, tag) { return new Element(tag); },
    createTextNode(t) { return new Text(t); },
    createComment(d) { return new Comment(d); },
    createDocumentFragment() { return new DocumentFragment(); },
    querySelector(sel) { return root.querySelector(sel); },
    querySelectorAll(sel) { return root.querySelectorAll(sel); },
    getElementById(id) { return root.querySelector('#' + id); },
    createTreeWalker(node, whatToShow) {
      const list = [];
      const walk = n => {
        for (const c of n.childNodes) {
          if (whatToShow === 128) { if (c.nodeType === 8) list.push(c); }
          else list.push(c);
          walk(c);
        }
      };
      walk(node);
      let idx = -1;
      return {
        currentNode: node,
        nextNode() { idx++; if (idx >= list.length) return null; this.currentNode = list[idx]; return this.currentNode; }
      };
    },
    addEventListener() {},
    dispatchEvent() {},
    CustomEvent: class CustomEvent { constructor(type, init = {}) { this.type = type; this.detail = init.detail; } }
  };
  const sandbox = {
    console, setTimeout, clearTimeout, setInterval, clearInterval, Promise, URL, URLSearchParams,
    queueMicrotask, Node, Element, Text, Comment, DocumentFragment,
    document: doc,
    NodeFilter: { SHOW_COMMENT: 128, SHOW_ALL: 0xFFFFFFFF },
    location: { pathname: u.pathname, search: u.search, hash: '', href: u.href, origin: u.origin },
    history: {
      state: null,
      pushState(st, t, url) { this.state = st; if (url != null) { const nu = new URL(String(url), u.origin); historyCalls.push({ kind: 'push', url: nu.pathname + nu.search }); sandbox.location.href = nu.href; sandbox.location.pathname = nu.pathname; sandbox.location.search = nu.search; } },
      replaceState(st, t, url) { this.state = st; if (url != null) { const nu = new URL(String(url), u.origin); historyCalls.push({ kind: 'replace', url: nu.pathname + nu.search }); sandbox.location.href = nu.href; sandbox.location.pathname = nu.pathname; sandbox.location.search = nu.search; } }
    },
    addEventListener() {},
    dispatchEvent() {},
    CustomEvent: class CustomEvent { constructor(type, init = {}) { this.type = type; this.detail = init.detail; } },
    EventSource: class FakeEventSource { constructor() {} addEventListener() {} close() {} },
    requestAnimationFrame: fn => setTimeout(fn, 0)
  };
  sandbox.window = sandbox;
  sandbox.self = sandbox;
  sandbox.globalThis = sandbox;
  const ctx = vm.createContext(sandbox);
  return { root, document: doc, window: sandbox, ctx, historyCalls };
}

export function loadScriptsFromHtml(dom, html, distDir) {
  const scripts = dom.root.querySelectorAll('script');
  for (const sc of scripts) {
    if (sc.getAttribute('type') === 'application/json') continue;
    const src = sc.getAttribute('src');
    if (src) {
      if (src.includes('/hmr.js')) continue;
      const clean = src.split('?')[0].split('/').pop();
      const filePath = nodePath.join(distDir, clean);
      if (fs.existsSync(filePath)) {
        vm.runInContext(fs.readFileSync(filePath, 'utf8'), dom.ctx, { filename: clean });
      }
    } else if (sc.textContent.trim()) {
      vm.runInContext(sc.textContent, dom.ctx, { filename: 'inline.js' });
    }
  }
  if (dom.window.__lyn && typeof dom.window.__lyn.hydrateAll === 'function') dom.window.__lyn.hydrateAll();
}
