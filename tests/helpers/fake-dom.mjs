// DOM mínimo para testar a pilha, os componentes e o teclado sem navegador. Não tenta ser completo: só o que ui-*.js e keyboard.js usam.
const ELEMENT = 1;
export class FakeClassList {
  constructor(owner) { this.owner = owner; this.set = new Set(); }
  sync() { this.owner._class = [...this.set].join(' '); }
  add(...names) { names.forEach(n => n && this.set.add(n)); this.sync(); }
  remove(...names) { names.forEach(n => this.set.delete(n)); this.sync(); }
  contains(name) { return this.set.has(name); }
  toggle(name, force) { const on = force === undefined ? !this.set.has(name) : !!force; if (on) this.set.add(name); else this.set.delete(name); this.sync(); return on; }
}
export class FakeElement {
  constructor(tag, doc) {
    this.tagName = tag.toUpperCase(); this.ownerDocument = doc; this.children = []; this.parentNode = null; this.attrs = {}; this._text = '';
    this.classList = new FakeClassList(this); this._class = ''; this.style = {}; this.hidden = false; this.disabled = false; this.tabIndex = 0;
    this.listeners = {}; this.scrollTop = 0; this.rect = null; this.clicks = 0; this.focused = false; this.isConnected = false;
  }
  get className() { return this._class; }
  set className(value) { this.classList.set = new Set(String(value).split(/\s+/).filter(Boolean)); this.classList.sync(); }
  get dataset() { const self = this; return new Proxy({}, { get: (_, name) => self.attrs['data-' + String(name).replace(/[A-Z]/g, c => '-' + c.toLowerCase())] }); }
  get id() { return this.attrs.id || ''; }
  set id(value) { this.attrs.id = value; }
  get type() { return this.attrs.type; }
  set type(value) { this.attrs.type = value; }
  setAttribute(name, value) { this.attrs[name] = String(value); if (name === 'class') this.className = value; }
  getAttribute(name) { return name === 'class' ? this._class : (name in this.attrs ? this.attrs[name] : null); }
  hasAttribute(name) { return name in this.attrs; }
  get textContent() { return this.children.length ? this._text + this.children.map(c => c.textContent).join('') : this._text; }
  set textContent(value) { this.children.forEach(c => { c.parentNode = null; mark(c, false); }); this.children = []; this._text = String(value); }
  get innerHTML() { return this._html || ''; }
  set innerHTML(value) { this._html = String(value); this.children.forEach(c => { c.parentNode = null; mark(c, false); }); this.children = []; this._text = ''; }
  appendChild(child) { if (child.parentNode) child.parentNode.removeChild(child); child.parentNode = this; this.children.push(child); mark(child, this.isConnected); return child; }
  removeChild(child) { const i = this.children.indexOf(child); if (i !== -1) { this.children.splice(i, 1); child.parentNode = null; mark(child, false); } return child; }
  remove() { if (this.parentNode) this.parentNode.removeChild(this); }
  contains(node) { for (let n = node; n; n = n.parentNode) if (n === this) return true; return false; }
  get offsetParent() { return this.isConnected && !this.hidden ? {} : null; }
  addEventListener(name, fn) { (this.listeners[name] ||= []).push(fn); }
  removeEventListener(name, fn) { this.listeners[name] = (this.listeners[name] || []).filter(f => f !== fn); }
  focus() { const doc = this.ownerDocument; if (doc.activeElement && doc.activeElement !== this) doc.activeElement.focused = false; doc.activeElement = this; this.focused = true; }
  click() { if (this.disabled) return; this.clicks++; const event = { target: this, preventDefault() {}, detail: 0 }; if (this.onclick) this.onclick(event); (this.listeners.click || []).forEach(f => f(event)); }
  getBoundingClientRect() { return this.rect || { left: 0, right: 0, top: 0, bottom: 0, width: 0, height: 0 }; }
  closest(selector) { for (let n = this; n && n.tagName; n = n.parentNode) if (n.matches(selector)) return n; return null; }
  matches(selector) { return selector.split(',').some(part => matchOne(this, part.trim())); }
  querySelectorAll(selector) { const out = []; walk(this, n => { if (n !== this && n.matches(selector)) out.push(n); }); return out; }
  querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
}
function mark(node, connected) { node.isConnected = connected; node.children.forEach(c => mark(c, connected)); }
function walk(node, visit) { visit(node); node.children.forEach(c => walk(c, visit)); }
function matchOne(node, selector) {
  // Suporta tag, #id, .classe, [atributo], [atributo="x"] e :not(:disabled), combinados sem espaço.
  const re = /(^[a-z0-9]+)|(#[\w-]+)|(\.[\w-]+)|(\[[\w-]+(?:="[^"]*")?\])|(:not\(:disabled\))/gi;
  let rest = selector, ok = true, seen = false, m;
  while ((m = re.exec(selector))) {
    seen = true; const token = m[0];
    if (/^[a-z0-9]/i.test(token)) ok &&= node.tagName === token.toUpperCase();
    else if (token[0] === '#') ok &&= node.id === token.slice(1);
    else if (token[0] === '.') ok &&= node.classList.contains(token.slice(1));
    else if (token[0] === '[') { const [, name, value] = /\[([\w-]+)(?:="([^"]*)")?\]/.exec(token); ok &&= value === undefined ? node.hasAttribute(name) : node.attrs[name] === value; }
    else ok &&= !node.disabled;
  }
  return seen && ok;
}
export function createDocument() {
  const doc = { activeElement: null, listeners: {}, createElement: tag => new FakeElement(tag, doc), documentElement: null, body: null, head: null,
    addEventListener(name, fn) { (doc.listeners[name] ||= []).push(fn); }, removeEventListener(name, fn) { doc.listeners[name] = (doc.listeners[name] || []).filter(f => f !== fn); },
    getElementById(id) { return doc.body.querySelector('#' + id); }, querySelectorAll(selector) { return doc.body.querySelectorAll(selector); }, hidden: false };
  doc.documentElement = doc.createElement('html'); doc.body = doc.createElement('body'); doc.head = doc.createElement('head');
  doc.documentElement.appendChild(doc.head); doc.documentElement.appendChild(doc.body); mark(doc.documentElement, true);
  doc.activeElement = doc.body;
  return doc;
}

// Carrega os arquivos de interface do PC num contexto isolado, com DOM falso e relógio controlado.
import vm from 'node:vm';
import { readFileSync } from 'node:fs';
export function loadUi(files = ['tv/ui-stack.js', 'tv/ui-controls.js'], extra = {}) {
  const document = createDocument(); let now = 0, next = 0; const tasks = new Map(), sounds = [];
  const ctx = { document, setTimeout: (fn, ms) => { tasks.set(++next, { fn, at: now + (ms || 0) }); return next; }, clearTimeout: id => tasks.delete(id), ...extra };
  vm.createContext(ctx);
  for (const file of files) vm.runInContext(readFileSync(file, 'utf8'), ctx, { filename: file });
  const tick = ms => { now += ms; for (const [id, task] of [...tasks]) if (task.at <= now) { tasks.delete(id); task.fn(); } };
  ctx.SPUi.configure({ sound: kind => sounds.push(kind) });
  const key = (keyCode, props = {}) => { const event = { keyCode, controller: true, repeat: false, prevented: false, preventDefault() { this.prevented = true; }, ...props }; event.handled = ctx.SPUi.handleKey(event); return event; };
  const flush = async () => { for (let i = 0; i < 6; i++) await Promise.resolve(); };
  return { ctx, document, tick, key, flush, sounds, ui: ctx.SPUi };
}
export function button(document, id, parent = document.body) { const b = document.createElement('button'); b.id = id; parent.appendChild(b); return b; }
