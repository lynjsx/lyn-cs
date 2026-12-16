/*
 * C#-in-the-browser stdlib for lyn-cs (.lyncs).
 * Parsed by runtime/build.mjs into runtime/dist/cs.json so pages ship ONLY the helpers they call.
 */
(({ php, global }) => {
  function isMap(v) {
    return v !== null && typeof v === 'object' && !Array.isArray(v);
  }
  function toStr(v) {
    if (v === null || v === undefined) return '';
    if (typeof v === 'boolean') return v ? 'True' : 'False';
    return String(v);
  }
  function toNum(v) {
    const n = Number(v);
    return Number.isNaN(n) ? 0 : n;
  }
  function lynPermissions() {
    if (Array.isArray(global.__lyn_permissions)) return global.__lyn_permissions;
    if (global.document && typeof global.document.querySelector === 'function') {
      const meta = global.document.querySelector('meta[name="lyn-permissions"]');
      if (meta) {
        try {
          const parsed = JSON.parse(meta.getAttribute('content') || '[]');
          if (Array.isArray(parsed)) return parsed;
        } catch (_) {}
      }
    }
    return [];
  }

  const cs = {
    truthy(v) {
      return v !== false && v !== null && v !== undefined && v !== '' && v !== 0;
    },
    str(v) {
      if (v === null || v === undefined) return '';
      return String(v);
    },
    num(v) {
      return toNum(v);
    },
    toInt(v) {
      return Math.trunc(toNum(v));
    },
    toDouble(v) {
      return toNum(v);
    },
    ceilDiv(a, b) {
      const d = Math.trunc(toNum(b));
      return d <= 0 ? 0 : Math.ceil(Math.trunc(toNum(a)) / d);
    },
    eq(a, b) {
      return a === b || (a != null && b != null && String(a) === String(b));
    },
    ne(a, b) {
      return !cs.eq(a, b);
    },
    get(obj, key, fallback) {
      if (obj === null || obj === undefined) return fallback === undefined ? null : fallback;
      if (Array.isArray(obj)) {
        const idx = Math.trunc(toNum(key));
        return idx >= 0 && idx < obj.length ? obj[idx] : (fallback === undefined ? null : fallback);
      }
      if (Object.prototype.hasOwnProperty.call(obj, key)) {
        const val = obj[key];
        return val === undefined ? (fallback === undefined ? null : fallback) : val;
      }
      return fallback === undefined ? null : fallback;
    },
    size(v) {
      if (Array.isArray(v)) return v.length;
      if (typeof v === 'string') return v.length;
      if (isMap(v)) return Object.keys(v).length;
      return 0;
    },
    len(v) {
      return cs.size(v);
    },
    isEmpty(v) {
      return cs.size(v) === 0;
    },
    upper(s) {
      return cs.str(s).toUpperCase();
    },
    lower(s) {
      return cs.str(s).toLowerCase();
    },
    trim(s) {
      return cs.str(s).trim();
    },
    contains(haystack, needle) {
      if (Array.isArray(haystack)) return haystack.some((x) => cs.eq(x, needle));
      return cs.str(haystack).includes(cs.str(needle));
    },
    startsWith(s, prefix) {
      return cs.str(s).startsWith(cs.str(prefix));
    },
    endsWith(s, suffix) {
      return cs.str(s).endsWith(cs.str(suffix));
    },
    replace(s, oldVal, newVal) {
      return cs.str(s).split(cs.str(oldVal)).join(cs.str(newVal));
    },
    substring(s, start, length) {
      const str = cs.str(s);
      const a = Math.max(0, Math.trunc(toNum(start)));
      if (length === undefined || length === null) return str.slice(a);
      return str.slice(a, a + Math.max(0, Math.trunc(toNum(length))));
    },
    join(sep, list) {
      return Array.isArray(list) ? list.map((x) => (x == null ? '' : String(x))).join(cs.str(sep)) : cs.str(list);
    },
    split(s, sep) {
      return cs.str(s).split(cs.str(sep));
    },
    map(arr, fn) {
      return Array.isArray(arr) ? arr.map((v, i) => fn(v, i)) : [];
    },
    filter(arr, fn) {
      return Array.isArray(arr) ? arr.filter((v, i) => cs.truthy(fn(v, i))) : [];
    },
    find(arr, fn) {
      return Array.isArray(arr) ? (arr.find((v, i) => cs.truthy(fn(v, i))) ?? null) : null;
    },
    any(arr, fn) {
      if (!Array.isArray(arr)) return false;
      return fn ? arr.some((v, i) => cs.truthy(fn(v, i))) : arr.length > 0;
    },
    all(arr, fn) {
      return Array.isArray(arr) ? arr.every((v, i) => cs.truthy(fn(v, i))) : true;
    },
    count(arr, fn) {
      if (!Array.isArray(arr)) return 0;
      return fn ? arr.filter((v, i) => cs.truthy(fn(v, i))).length : arr.length;
    },
    sort(arr, cmp) {
      if (!Array.isArray(arr)) return [];
      const copy = arr.slice();
      return cmp ? copy.sort(cmp) : copy.sort((a, b) => cs.str(a).localeCompare(cs.str(b)));
    },
    reverse(arr) {
      return Array.isArray(arr) ? arr.slice().reverse() : Array.from(cs.str(arr)).reverse().join('');
    },
    concat(arr, item) {
      const base = Array.isArray(arr) ? arr : [];
      return Array.isArray(item) ? base.concat(item) : base.concat([item]);
    },
    keys(m) {
      return isMap(m) ? Object.keys(m) : [];
    },
    values(m) {
      return isMap(m) ? Object.values(m) : [];
    },
    min(...args) {
      const flat = args.length === 1 && Array.isArray(args[0]) ? args[0] : args;
      return flat.length ? Math.min(...flat.map(toNum)) : null;
    },
    max(...args) {
      const flat = args.length === 1 && Array.isArray(args[0]) ? args[0] : args;
      return flat.length ? Math.max(...flat.map(toNum)) : null;
    },
    sum(arr, fn) {
      if (!Array.isArray(arr)) return 0;
      let acc = 0;
      for (let i = 0; i < arr.length; i++) acc += toNum(fn ? fn(arr[i], i) : arr[i]);
      return acc;
    },
    abs(v) {
      return Math.abs(toNum(v));
    },
    round(v, digits) {
      const n = toNum(v);
      const d = digits === undefined || digits === null ? 0 : Math.trunc(toNum(digits));
      const f = Math.pow(10, d);
      return Math.round(n * f) / f;
    },
    floor(v) {
      return Math.floor(toNum(v));
    },
    ceil(v) {
      return Math.ceil(toNum(v));
    },
    formatNumber(v, decimals) {
      const d = decimals === undefined || decimals === null ? 2 : Math.max(0, Math.trunc(toNum(decimals)));
      return toNum(v).toLocaleString('en-US', { minimumFractionDigits: d, maximumFractionDigits: d });
    },
    range(from, to) {
      const a = Math.trunc(toNum(from));
      const b = Math.trunc(toNum(to));
      const out = [];
      for (let i = a; i <= b; i++) out.push(i);
      return out;
    },
    slice(arr, from, to) {
      if (!Array.isArray(arr)) return [];
      const n = arr.length;
      const a = Math.max(0, Math.min(n, Math.trunc(toNum(from))));
      const b = to === undefined || to === null ? n : Math.max(a, Math.min(n, Math.trunc(toNum(to))));
      return arr.slice(a, b);
    },
    unique(arr) {
      if (!Array.isArray(arr)) return [];
      const out = [];
      for (const item of arr) {
        if (!out.some((x) => cs.eq(x, item))) out.push(item);
      }
      return out;
    },
    flatten(arr) {
      if (!Array.isArray(arr)) return [];
      return arr.reduce((acc, x) => acc.concat(Array.isArray(x) ? x : [x]), []);
    },
    chunk(arr, size) {
      if (!Array.isArray(arr)) return [];
      const sz = Math.max(1, Math.trunc(toNum(size)));
      const out = [];
      for (let i = 0; i < arr.length; i += sz) out.push(arr.slice(i, i + sz));
      return out;
    },
    sortBy(arr, key, desc) {
      if (!Array.isArray(arr)) return [];
      const numeric = (v) => (typeof v === 'number' || (typeof v === 'string' && v.trim() !== '' && !Number.isNaN(Number(v))));
      const sign = desc === true ? -1 : 1;
      return arr.slice().sort((x, y) => {
        const a = x === null || x === undefined ? null : x[key];
        const b = y === null || y === undefined ? null : y[key];
        let c;
        if (numeric(a) && numeric(b)) c = Number(a) - Number(b);
        else {
          const sa = cs.str(a).toLowerCase();
          const sb = cs.str(b).toLowerCase();
          c = sa < sb ? -1 : (sa > sb ? 1 : 0);
        }
        return sign * (c < 0 ? -1 : (c > 0 ? 1 : 0));
      });
    },
    withKey(m, key, value) {
      // Copied key by key as own data properties: Object.assign would turn an own "__proto__" key into the
      // copy's prototype
      const out = {};
      const put = (k, v) => Object.defineProperty(out, k, { value: v, writable: true, enumerable: true, configurable: true });
      if (isMap(m)) for (const k of Object.keys(m)) put(k, m[k]);
      put(cs.str(key), value);
      return out;
    },
    without(arr, item) {
      return Array.isArray(arr) ? arr.filter((v) => !cs.eq(v, item)) : [];
    },
    fieldErrors(err) {
      const errs = err && err.data && err.data.errors;
      const out = {};
      if (!isMap(errs)) return out;
      for (const k of Object.keys(errs)) {
        const v = errs[k];
        out[k] = Array.isArray(v) ? (v.length ? v[0] : '') : v;
      }
      return out;
    },
    zIndex(layer, offset) {
      const base = { base: 0, dropdown: 1000, sticky: 1100, overlay: 1200, modal: 1300, popover: 1400, toast: 1500, tooltip: 1600 };
      return (base[cs.str(layer || 'base')] ?? 0) + toNum(offset);
    },
    zIndexNext(layer) {
      const store = (global.__lynZ || (global.__lynZ = {}));
      const key = cs.str(layer || 'modal');
      const cur = store[key] !== undefined ? store[key] : cs.zIndex(key, 0);
      const next = cur + 1;
      store[key] = next;
      return next;
    },
    zIndexRelease(layer, val) {
      const store = (global.__lynZ || (global.__lynZ = {}));
      const key = cs.str(layer || 'modal');
      if (store[key] === val) store[key] = Math.max(cs.zIndex(key, 0), val - 1);
      return null;
    },
    is_allowed(permission) {
      const rawKey = cs.str(permission).trim().toLowerCase();
      if (!rawKey) return false;
      const wanted = rawKey.split(/[|,]+/).map((s) => s.trim()).filter(Boolean);
      if (!wanted.length) return false;
      const grants = lynPermissions();
      for (let i = 0; i < wanted.length; i++) {
        const needle = wanted[i];
        for (let j = 0; j < grants.length; j++) {
          const g = cs.str(grants[j]).trim().toLowerCase();
          if (!g) continue;
          if (g === '*' || g === needle) return true;
          if (g.endsWith('.*') && needle.startsWith(g.slice(0, -1))) return true;
          if (g.endsWith(':*') && needle.startsWith(g.slice(0, -1))) return true;
        }
      }
      return false;
    },
    isAllowed(permission) {
      return cs.is_allowed(permission);
    }
  };

  return cs;
});
