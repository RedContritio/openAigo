// 把官方 renderer bundle 里的 i18n `messages` 对象求值出来，摊平后写成 JSON。
//
// 用法：node extract_i18n.js <index-*.js> <out.json>
//
// 之所以留在 JS：字典是对象字面量，靠展开运算符把子表拼进来，还有一处是"先建空对象，
// 再用 TABLE[e + ':'] = `Drive ${e}` 循环填满"。交给 V8 求值比用别的语言重写靠谱。
const fs = require('fs');
const path = require('path');

const [, , bundlePath, outPath] = process.argv;
if (!bundlePath || !outPath) {
  console.error('usage: node extract_i18n.js <index-*.js> <out.json>');
  process.exit(2);
}
const src = fs.readFileSync(bundlePath, 'utf8');

// 从 openIdx 处的 `{` 开始，按括号配对切出一个完整的对象字面量，跳过字符串里的括号。
function sliceObj(openIdx) {
  let depth = 0, quote = null;
  for (let i = openIdx; i < src.length; i++) {
    const c = src[i];
    if (quote) {
      if (c === '\\') { i++; continue; }
      if (c === quote) quote = null;
      continue;
    }
    if (c === '"' || c === "'" || c === '`') { quote = c; continue; }
    if (c === '{') depth++;
    else if (c === '}') { depth--; if (depth === 0) return src.slice(openIdx, i + 1); }
  }
  throw new Error('括号不配平，起点 ' + openIdx);
}

// 找 messages 对象的下标。**不靠压缩后的变量名**：那个名字每重新压缩一次就可能变。
// 主路径是快：认出 `Ti={`；认不到就退回结构识别 —— 语言键 `zh-cn` / `zh-tw` / `ko` / `en`
// 是官方自己写死在数据里的语义常量，压缩器改不掉。从第一个语言键往回找候选的 `{`，
// 取第一个"切片里四个语言键都在"的对象字面量。
const LOCALE_KEYS = ['zh-cn', 'zh-tw', 'ko', 'en'];

// 官方在每种语言对象里写着自己的 i18n id：`name:"en"` / `name:"zh-cn"` / …，
// 这四个是语义常量，压缩器改不掉，所以拿它们当结构化锚点。
const LOCALE_NAMES = ['en', 'zh-cn', 'zh-tw', 'ko'];

function findMessagesOpen() {
  // 1) Vue I18n 的 option 名 `messages` 是**公共 API**，压缩器不会改名。
  //    `messages:` 在 bundle 里不止一处（还有别的库自己的 i18n 配置），所以每个候选都要
  //    验证一遍：切出来的对象里必须真的有 `zhTw:{` 和 `ko:{` 这两个语言键。
  for (const option of src.matchAll(/messages\s*:\s*([A-Za-z_$][\w$]*)/g)) {
    const ident = option[1].replace(/\$/g, '\\$');
    const decl = new RegExp('[^\\w$.]' + ident + '\\s*=\\s*(\\{)');
    const hit = decl.exec(src);
    if (!hit) continue;
    const open = hit.index + hit[0].length - 1;
    let text;
    try {
      text = sliceObj(open);
    } catch (e) {
      continue;
    }
    if (text.includes('zhTw:{') && text.includes('ko:{')) {
      return {
        open,
        how: 'messages:<标识符> 指向的对象（option 名是 API，压不掉）',
      };
    }
  }

  // 2) 语言键 `zhTw:{` 是官方数据，压不掉。往回取最近的赋值形态 `X={` ——
  //    对象内部用的是 `:`，所以赋值形态很少，不会被几千层嵌套淹掉。
  const locale = src.indexOf('zhTw:{');
  if (locale >= 0) {
    const assigns = [...src.slice(0, locale).matchAll(/[A-Za-z_$][\w$]*=\s*\{/g)];
    if (assigns.length) {
      const last = assigns[assigns.length - 1];
      return {
        open: last.index + last[0].length - 1,
        how: 'zhTw:{ 回溯到的赋值对象（语言键压不掉）',
      };
    }
  }

  // 3) 老路径，留着兜最坏情况。
  const fast = src.indexOf('Ti={');
  if (fast >= 0) return { open: fast + 'Ti={'.length - 1, how: '变量名 Ti={（最后兜底）' };

  throw new Error('bundle 里既没有 messages:<标识符>、也没有 zhTw:{ 或 Ti={：这不是含 i18n 字典的 chunk');
}

const found = findMessagesOpen();
const start = found.open;
console.log('messages 对象：' + found.how + ' @' + found.open);
const literal = sliceObj(found.open);

const cache = Object.create(null);
function resolve(name) {
  if (name in cache) return cache[name];
  const esc = name.replace(/\$/g, '\\$');
  const re = new RegExp('(?<![\\w$.])(?:const|let|var)?\\s*' + esc + '\\s*=\\s*(\\{)');
  const m = re.exec(src.slice(0, start));
  if (!m) {
    console.log('未解析的子表', name);
    cache[name] = {};
    return cache[name];
  }
  const open = m.index + m[0].length - 1;
  const text = sliceObj(open);
  if (text === '{}') {
    // 先建空表、再用循环填：TABLE[e + ":"] = `Drive ${e}`。
    const run = src.slice(open, open + 4000);
    const asg = new RegExp('\\b' + esc + '\\[e\\s*\\+\\s*["\']:["\']\\]\\s*=\\s*`([^`]*)`');
    const hit = asg.exec(run);
    const tbl = {};
    if (hit) {
      for (let code = 65; code <= 90; code++) {
        const letter = String.fromCharCode(code);
        tbl[letter + ':'] = hit[1].replace(/\$\{e\}/g, letter);
      }
      console.log('循环生成的子表', name, Object.keys(tbl).length);
    } else {
      console.log('没认出循环生成的子表', name);
    }
    cache[name] = tbl;
    return tbl;
  }
  const deps = [...new Set([...text.matchAll(/\.\.\.\s*([A-Za-z_$][\w$]*)/g)].map(x => x[1]))];
  const args = deps.map(d => resolve(d));
  const value = new Function(...deps, 'return (' + text + ')')(...args);
  cache[name] = value;
  console.log('子表', name, Object.keys(value).length, deps.length ? '（依赖 ' + deps.join(',') + '）' : '');
  return value;
}

const deps = [...new Set([...literal.matchAll(/\.\.\.\s*([A-Za-z_$][\w$]*)/g)].map(x => x[1]))];
const args = deps.map(d => resolve(d));
const messages = new Function(...deps, 'return (' + literal + ')')(...args);

function flatten(o, prefix, out) {
  for (const [k, v] of Object.entries(o)) {
    if (k === 'name' || k === 'el') continue;
    const key = prefix ? prefix + '.' + k : k;
    if (v && typeof v === 'object') flatten(v, key, out);
    else out[key] = v;
  }
  return out;
}

const result = {};
for (const [loc, obj] of Object.entries(messages)) {
  // 每个语言对象自己带着 i18n id（"zh-tw"），LangTable 的列名就是它。
  const id = typeof obj.name === 'string' ? obj.name : loc;
  result[id] = flatten(obj, '', {});
  console.log(id, Object.keys(result[id]).length);
}
fs.writeFileSync(outPath, JSON.stringify(result, null, 1) + '\n', 'utf8');
console.log('写好了 ' + path.basename(outPath));
