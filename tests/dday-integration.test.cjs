const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { spawnSync } = require('node:child_process');
const path = require('node:path');
const source = fs.readFileSync(path.join(__dirname, '../Resources/app.js'), 'utf8');
const html = fs.readFileSync(path.join(__dirname, '../Resources/index.html'), 'utf8');

// DOM/bridge test doubles: these execute the actual application script, not a browser layout engine.
function fixture() {
  const nodes = new Map(), listeners = {}, calls = [], timers = new Map();
  let timerId = 0;
  const document = {
    hidden: false, activeElement: null, body: { dataset: {} },
    addEventListener(name, fn) { (listeners[name] ||= []).push(fn); },
    querySelector: selector => get(selector), querySelectorAll: () => [],
  };
  function get(selector) {
    if (!nodes.has(selector)) nodes.set(selector, {
      id: selector.slice(1), hidden: false, value: '', checked: false, disabled: false,
      dataset: {}, innerHTML: '', textContent: '', style: {}, isConnected: true, inert: false,
      classList: { toggle() {} }, listeners: {}, attrs: {},
      setAttribute(key, value) { this.attrs[key] = value; }, getAttribute(key) { return this.attrs[key]; },
      addEventListener(name, fn) { this.listeners[name] = fn; },
      focus() { document.activeElement = this; }, matches: () => false,
      insertAdjacentHTML(_, text) { this.innerHTML += text; },
      querySelectorAll: () => [],
      reset() { get('#dday-title').value = ''; get('#dday-date').value = ''; get('#dday-pinned').checked = false; },
    });
    return nodes.get(selector);
  }
  for (const match of html.matchAll(/id="([^"]+)"/g)) get('#' + match[1]);
  get('#dday-manager').hidden = true;
  get('#settings').hidden = true;
  const context = vm.createContext({
    document, Date, console,
    setTimeout(fn, delay) { const id = ++timerId; timers.set(id, { fn, delay }); return id; },
    clearTimeout(id) { timers.delete(id); },
    window: { addEventListener() {}, orbitPlatform: {
      name: 'windows', canSend: () => true, post: message => calls.push(message),
      shortcut: () => 'Ctrl K', launchAtLoginSupported: () => false, agentHelp: () => '',
      agentActionLabel: () => '', hasMeeting: () => false,
    } },
  });
  vm.runInContext(source, context);
  const snapshot = overrides => context.window.orbit.receive({ kind: 'snapshot', files: [], agents: [],
    events: [], tasks: [], statuses: [], settings: {}, capabilities: { dday: true },
    theme: 'moss', ddays: [], ...overrides });
  snapshot();
  const submit = () => get('#dday-form').listeners.submit({ preventDefault() {} });
  return { context, get, document, calls, listeners, snapshot, submit, timers };
}
function item(id, extra = {}) {
  return { id, title: '합성 시험 날짜', targetDate: '2030-01-02', pinned: false, archived: false,
    createdAt: '2026-01-01T00:00:00Z', updatedAt: '2026-01-01T00:00:00Z', ...extra };
}

test('stale calendar snapshot shows only events overlapping the current seven local days', () => {
  const f = fixture(), now = new Date();
  const at = (days, hour = 0) => new Date(now.getFullYear(), now.getMonth(), now.getDate() + days, hour).getTime() / 1000;
  const event = (id, start, end) => ({id, title:id, start, end, allDay:false});
  f.snapshot({settings:{googleConnected:true},statuses:[{source:'calendar',state:'error',message:'fixture-error'}],
    events:[event('ended-yesterday',at(-1,9),at(-1,10)),event('ended-at-midnight',at(-1),at(0)),
      event('spans-today',at(-1,23),at(0,1)),event('later-this-week',at(6,12),at(6,13)),
      event('next-week',at(7),at(7,1))]});
  const markup = f.get('#calendar-list').innerHTML;
  assert.match(markup,/오늘/);assert.match(markup,/spans-today/);assert.match(markup,/later-this-week/);
  assert.doesNotMatch(markup,/ended-yesterday|ended-at-midnight|next-week/);
  assert.match(markup,/fixture-error/);
  assert.equal(String(f.get('#calendar-count').textContent),'2');
});

const localStatuses = (state = 'connected') => ['drive','obsidian','codex','claude'].map(source => ({source,state,message:'fixture'}));
test('updates reflect the native release, preparation state, and preference', async () => {
  const f=fixture();
  assert.equal(f.get('#update-section').hidden,true);
  const update={version:'windows-2026.11.28-2',enabled:true,busy:true,message:'검증 중',ready:null};
  f.snapshot({update});
  assert.equal(f.get('#check-update').disabled,true);
  assert.equal(f.get('#restart-update').hidden,true);
  f.snapshot({update:{...update,busy:false,ready:'windows-2026.12.01'}});
  assert.equal(f.get('#restart-update').hidden,false);
  assert.match(f.get('#update-status').textContent,/windows-2026.12.01/);
  const offered=f.get('#auto-update').onchange({target:{checked:false}});
  const last=f.calls.at(-1);
  assert.equal(last.action,'autoUpdate');assert.equal(last.value,false);
  f.context.window.orbit.receive({kind:'reply',request:last.request});
  await offered;
  f.get('#restart-update').onclick();
  assert.equal(f.calls.at(-1).action,'restartUpdate');
});
test('local tabs distinguish initial reading, connected empty, and connection required', () => {
  const f=fixture();
  f.snapshot({refreshing:true});
  assert.match(f.get('#file-list').innerHTML,/읽고 있습니다/);
  assert.match(f.get('#agent-list').innerHTML,/읽고 있습니다/);
  assert.doesNotMatch(f.get('#file-list').innerHTML,/연결 설정|표시할 최근 파일/);
  f.snapshot({refreshing:false,statuses:localStatuses()});
  assert.match(f.get('#file-list').innerHTML,/표시할 최근 파일이 없습니다/);
  assert.match(f.get('#agent-list').innerHTML,/로컬 작업 기록이 없습니다/);
  assert.doesNotMatch(f.get('#file-list').innerHTML,/연결 설정/);
  f.snapshot({refreshing:false,statuses:localStatuses('disconnected')});
  assert.match(f.get('#file-list').innerHTML,/연결이 필요합니다/);
  assert.match(f.get('#agent-list').innerHTML,/data-action="settings"/);
});
test('local read errors show safe recovery actions without echoing raw exceptions', () => {
  const f=fixture();
  f.snapshot({statuses:localStatuses('error').map(s=>({...s,message:'PRIVATE_EXCEPTION_MARKER'}))});
  for(const id of ['#file-list','#agent-list','#recent-preview','#agents-preview']) {
    assert.match(f.get(id).innerHTML,/읽지 못했습니다/);
    assert.match(f.get(id).innerHTML,/data-action="refresh"/);
    assert.match(f.get(id).innerHTML,/data-action="settings"/);
    assert.doesNotMatch(f.get(id).innerHTML,/PRIVATE_EXCEPTION_MARKER|기록이 없습니다|표시할 최근 파일이 없습니다/);
  }
});
test('local notices follow the active source filter and preserve usable cards', () => {
  const f=fixture();
  f.snapshot({statuses:localStatuses().map(s=>s.source==='claude'||s.source==='drive'?{...s,state:'error'}:s),
    files:[{id:'f',source:'obsidian',name:'fixture.md',parent:'fixture',modified:1}],
    agents:[{id:'a',provider:'codex',title:'fixture',updated:1}]});
  assert.match(f.get('#file-list').innerHTML,/읽지 못했습니다/);
  assert.match(f.get('#file-list').innerHTML,/data-file="f"/);
  assert.match(f.get('#agent-list').innerHTML,/data-agent="a"/);
  vm.runInContext("fileSource='obsidian';agentProvider='codex';renderFiles();renderAgents()",f.context);
  assert.doesNotMatch(f.get('#file-list').innerHTML,/읽지 못했습니다|Drive ·/);
  assert.doesNotMatch(f.get('#agent-list').innerHTML,/읽지 못했습니다|Claude Code ·/);
});
test('partial local scans keep cards and expose partial coverage for the active filter', () => {
  const f=fixture();
  f.snapshot({statuses:localStatuses().map(s=>s.source==='drive'?{...s,limited:true}:s),files:[{id:'f',source:'drive',name:'fixture.md',parent:'fixture',modified:1}]});
  assert.match(f.get('#file-list').innerHTML,/일부 범위만 검색/);
  assert.match(f.get('#file-list').innerHTML,/data-file="f"/);
  assert.match(f.get('#file-description').textContent,/일부 범위/);
  vm.runInContext("fileSource='obsidian';renderFiles()",f.context);
  assert.doesNotMatch(f.get('#file-list').innerHTML,/일부 범위/);
  assert.doesNotMatch(f.get('#file-description').textContent,/일부 범위/);
});
test('local recovery actions open settings or request a refresh through the existing bridge', async () => {
  const f=fixture();f.snapshot({statuses:localStatuses('error')});
  const click=action=>f.listeners.click[0]({target:{closest:()=>({disabled:false,dataset:{action},getAttribute:()=>null})}});
  await click('settings');assert.equal(f.get('#settings').hidden,false);
  click('refresh');assert.equal(f.calls.at(-1).action,'refresh');
  f.snapshot({refreshing:true,statuses:localStatuses('error')});
  assert.match(f.get('#file-list').innerHTML,/data-action="refresh" disabled/);
});

test('today renders 0/1/3/4 items without Google, excludes archived, and escapes titles', () => {
  const f = fixture();
  for (const count of [0, 1, 3, 4]) {
    f.snapshot({ ddays: Array.from({ length: count }, (_, i) => item(String(i))) });
    assert.equal((f.get('#dday-section').innerHTML.match(/class="dday-card /g) || []).length, Math.min(3, count));
  }
  f.snapshot({ ddays: [item('a', { title: '<img onerror="x"> & 긴 제목' }), item('b', { archived: true })] });
  assert.match(f.get('#dday-section').innerHTML, /&lt;img/);
  assert.doesNotMatch(f.get('#dday-section').innerHTML, /data-dday-edit="b"/);
  f.snapshot({ capabilities: {} });
  assert.equal(f.get('#dday-section').hidden, true);
});

test('invalid form values never reach the bridge; failure preserves entered values', async () => {
  const f = fixture(); const writes = [];
  f.context.act = async (...args) => { writes.push(args); return false; };
  for (const [title, date] of [[' ', '2030-01-01'], ['fixture', '0000-01-01'], ['fixture', '2026-02-29'], ['a\tb', '2030-01-01']]) {
    f.get('#dday-title').value = title; f.get('#dday-date').value = date;
    await f.submit();
  }
  assert.equal(writes.length, 0);
  f.get('#dday-title').value = 'fixture'; f.get('#dday-date').value = '2030-01-01';
  await f.submit();
  assert.equal(writes.length, 1);
  assert.equal(f.get('#dday-title').value, 'fixture');
  assert.equal(f.get('#dday-form-error').hidden, false);
});

test('double submit sends one write until acknowledgement', async () => {
  const f = fixture(); let finish; let writes = 0;
  f.context.act = () => { writes++; return new Promise(resolve => { finish = resolve; }); };
  f.get('#dday-title').value = 'fixture'; f.get('#dday-date').value = '2030-01-01';
  const first = f.submit(); f.submit();
  assert.equal(writes, 1);
  assert.equal(f.get('#dday-save').disabled, true);
  finish(true); await first;
  assert.equal(f.get('#dday-save').disabled, false);
  assert.equal(f.get('#dday-title').value, '');
});

test('internal edit retains outside return focus and isolates covered controls', () => {
  const f = fixture(); f.snapshot({ ddays: [item('a')] });
  const outside = f.get('#settings-button'); outside.focus();
  f.context.openDdayManager();
  f.get('#dday-title').focus(); f.context.openDdayManager('a');
  assert.equal(f.get('#content').inert, true);
  f.context.closeDdayManager();
  assert.equal(f.document.activeElement, outside);
  assert.equal(f.get('#content').inert, false);
});

test('refresh preserves delete confirmation and unchanged manager controls', () => {
  const f = fixture(); const snapshot = { ddays: [item('a')] };
  f.snapshot(snapshot); f.context.openDdayManager();
  const list = f.get('#dday-list');
  let writes = 0, value = list.innerHTML;
  Object.defineProperty(list, 'innerHTML', { get: () => value, set: next => { writes++; value = next; } });
  f.snapshot(snapshot);
  assert.equal(writes, 0);
});

test('creation order remains stable when timestamps tie', () => {
  const f = fixture();
  assert.deepEqual(Array.from(f.context.ddaySort([item('z'), item('a')]), value => value.id), ['z', 'a']);
});

test('add, edit, pin, archive, restore, and confirmed delete dispatch local actions', async () => {
  const f=fixture(); let records=[]; const actions=[];
  f.context.act=async (action,args) => {
    actions.push(action);
    if(action==='addDday')records.push(item('a',args));
    if(action==='updateDday')Object.assign(records[0],args);
    if(action==='archiveDday')records[0].archived=args.value;
    if(action==='deleteDday')records=[];
    f.snapshot({ddays:records}); return true;
  };
  f.get('#dday-title').value='fixture';f.get('#dday-date').value='2030-01-01';await f.submit();
  f.context.openDdayManager('a');f.get('#dday-title').value='edited';await f.submit();
  assert.equal(records[0].title,'edited');
  const actionButton=action=>({dataset:{ddayId:'a',ddayAction:action}});
  await f.context.handleDdayAction(actionButton('pin'));assert.equal(records[0].pinned,true);
  await f.context.handleDdayAction(actionButton('archive'));assert.equal(records[0].archived,true);
  assert.doesNotMatch(f.get('#dday-section').innerHTML,/dday-card/);
  await f.context.handleDdayAction(actionButton('archive'));assert.equal(records[0].archived,false);
  const confirmation={dataset:{ddayDelete:'a'},getAttribute:()=>null};
  await f.listeners.click[0]({target:{closest:()=>confirmation}});
  assert.equal(actions.length,5); // Opening the confirmation alone must not delete.
  assert.equal(f.get('[data-dday-confirm="a"]').hidden,false);
  await f.context.handleDdayAction(actionButton('delete'));assert.equal(records.length,0);
  assert.deepEqual(actions,['addDday','updateDday','updateDday','archiveDday','archiveDday','deleteDday']);
});

test('a late save reply cannot erase a newly opened form', async () => {
  const f=fixture();let finish;
  f.context.act=()=>new Promise(resolve=>{finish=resolve});
  f.get('#dday-title').value='old';f.get('#dday-date').value='2030-01-01';
  const saving=f.submit();f.context.closeDdayManager();f.context.openDdayManager();
  finish(true);await saving;
  assert.equal(f.get('#dday-title').value,'');
  assert.equal(f.get('#dday-manager').hidden,false);
  assert.equal(f.get('#dday-save').disabled,false);
});

test('midnight refresh is one-shot, hidden views cancel it, and foreground reschedules', () => {
  const f=fixture();
  let midnight=Array.from(f.timers.values()).filter(timer=>timer.fn===f.context.refreshDdayClock);
  assert.equal(midnight.length,1);assert.ok(midnight[0].delay>0&&midnight[0].delay<=86400050);
  f.document.hidden=true;f.context.refreshDdayClock();
  assert.equal(Array.from(f.timers.values()).filter(timer=>timer.fn===f.context.refreshDdayClock).length,0);
  f.document.hidden=false;f.context.refreshDdayClock();
  assert.equal(Array.from(f.timers.values()).filter(timer=>timer.fn===f.context.refreshDdayClock).length,1);
});

test('corrupt-store state blocks writes while leaving the manager close control focused', async () => {
  const f=fixture();f.snapshot({ddayError:'fixture load failure'});f.context.openDdayManager();
  let writes=0;f.context.act=async()=>{writes++;return true};
  await f.submit();
  assert.equal(writes,0);assert.equal(f.get('#dday-save').disabled,true);
  assert.equal(f.document.activeElement,f.get('#dday-close'));
});

test('Tab and Shift-Tab stay inside the open manager', () => {
  const f=fixture();f.context.openDdayManager();
  const first=f.get('#dday-close'),last=f.get('#dday-archived-toggle');
  first.closest=last.closest=()=>null;f.get('#dday-manager').querySelectorAll=()=>[first,last];
  let prevented=0;last.focus();f.context.trapDdayFocus({key:'Tab',preventDefault(){prevented++}});
  assert.equal(f.document.activeElement,first);
  f.context.trapDdayFocus({key:'Tab',shiftKey:true,preventDefault(){prevented++}});
  assert.equal(f.document.activeElement,last);assert.equal(prevented,2);
});

test('settings traps focus, survives nested D-day, and restores its opener', () => {
  const f=fixture(),opener=f.get('#settings-button');opener.focus();f.context.settings(true,opener);
  const first=f.get('#settings-close'),last=f.get('#quit'),panel=f.get('#settings');
  first.closest=last.closest=()=>null;panel.querySelectorAll=()=>[first,last];panel.contains=node=>node===first||node===last;
  let prevented=0;last.focus();f.context.trapSettingsFocus({key:'Tab',preventDefault(){prevented++}});
  assert.equal(f.document.activeElement,first);
  f.context.trapSettingsFocus({key:'Tab',shiftKey:true,preventDefault(){prevented++}});
  assert.equal(f.document.activeElement,last);assert.equal(prevented,2);
  f.context.openDdayManager();f.context.closeDdayManager();
  assert.equal(f.get('#content').inert,true);assert.equal(panel.inert,false);
  f.context.settings(false);assert.equal(f.get('#content').inert,false);assert.equal(f.document.activeElement,opener);
});

test('physical KeyK shortcut works with Hangul and composition for Cmd and Ctrl', () => {
  for(const modifier of ['metaKey','ctrlKey'])for(const key of ['ㅏ','Process']){
    const f=fixture();f.context.settings(true,f.get('#settings-button'));let prevented=false;
    for(const listener of f.listeners.keydown)listener({key,code:'KeyK',[modifier]:true,isComposing:key==='Process',target:{matches:()=>false},preventDefault(){prevented=true}});
    assert.equal(prevented,true);assert.equal(f.get('#settings').hidden,true);assert.equal(f.document.activeElement,f.get('#file-search'));
  }
});

test('forced task change cannot bypass refresh, pending, or unknown write locks', async () => {
  for(const mutationState of ['idle','pending','unknown']){
    const f=fixture();f.snapshot({refreshing:mutationState==='idle',tasks:[{id:'fixture',completed:false,mutationState}]});
    let writes=0;f.context.act=async()=>{writes++;return true};
    const checkbox=f.get('#fixture-task');checkbox.matches=()=>true;checkbox.dataset.task='fixture';checkbox.checked=true;
    for(const listener of f.listeners.change)await listener({target:checkbox,preventDefault(){}});
    assert.equal(writes,0);assert.equal(checkbox.checked,false);
  }
});

test('task form appears only when the host can add tasks and Google is connected', () => {
  const f = fixture();
  assert.equal(f.get('#task-form').hidden, true);
  f.snapshot({ capabilities: { addTask: true } });
  assert.equal(f.get('#task-form').hidden, true);
  f.snapshot({ capabilities: { addTask: true }, settings: { googleConnected: true } });
  assert.equal(f.get('#task-form').hidden, false);
});

test('task add sends one trimmed write, clears on success, and keeps input on failure', async () => {
  const f = fixture(), submit = () => f.get('#task-form').listeners.submit({ preventDefault() {} });
  const writes = () => f.calls.filter(call => call.action === 'addTask');
  f.snapshot({ capabilities: { addTask: true }, settings: { googleConnected: true } });
  await submit();
  f.get('#task-title').value = 'fixture'; f.get('#task-due').value = '2027-02-29'; await submit();
  assert.equal(writes().length, 0);
  f.get('#task-title').value = ' fixture '; f.get('#task-due').value = '2030-01-02';
  const saving = submit(), repeated = submit();
  assert.equal(writes().length, 1);
  assert.equal(f.get('#task-add').disabled, true);
  const { action, request, ...args } = writes()[0];
  assert.deepEqual(args, { title: 'fixture', due: '2030-01-02' });
  f.context.window.orbit.receive({ kind: 'reply', request });
  await saving; await repeated;
  assert.equal(f.get('#task-title').value, '');
  assert.equal(f.get('#task-due').value, '');
  assert.equal(f.get('#task-add').disabled, false);
  f.get('#task-title').value = 'kept';
  const failing = submit();
  f.context.window.orbit.receive({ kind: 'reply', request: writes()[1].request, error: 'fixture' });
  await failing;
  assert.equal(f.get('#task-title').value, 'kept');
  assert.match(f.get('#toast').textContent, /다시 시도/);
});

test('event form needs the host capability, a Google connection, and the write grant', () => {
  const f = fixture(), shown = () => [f.get('#event-form').hidden, f.get('#event-reconnect').hidden];
  assert.deepEqual(shown(), [true, true]);
  f.snapshot({ capabilities: { addEvent: true }, settings: { googleConnected: true } });
  assert.deepEqual(shown(), [true, false]);
  f.snapshot({ capabilities: { addEvent: true }, settings: { googleConnected: true, googleCalendarWrite: true } });
  assert.deepEqual(shown(), [false, true]);
  f.snapshot({ settings: { googleConnected: true, googleCalendarWrite: true } });
  assert.deepEqual(shown(), [true, true]);
});

test('event add rejects bad times, sends one write, defaults to today, and keeps input on failure', async () => {
  const f = fixture(), submit = () => f.get('#event-form').listeners.submit({ preventDefault() {} });
  const writes = () => f.calls.filter(call => call.action === 'addEvent');
  const ids = ['#event-title', '#event-date', '#event-start', '#event-end'];
  const fill = (...values) => ids.forEach((id, index) => { f.get(id).value = values[index]; });
  f.snapshot({ capabilities: { addEvent: true }, settings: { googleConnected: true, googleCalendarWrite: true } });
  for (const invalid of [['', '2030-01-02', '', ''], ['fixture', '2027-02-29', '', ''],
    ['fixture', '2030-01-02', '', '10:00'], ['fixture', '2030-01-02', '10:00', '10:00']]) {
    fill(...invalid); await submit();
  }
  assert.equal(writes().length, 0);
  fill(' fixture ', '2030-01-02', '09:00', '10:30');
  const saving = submit(), repeated = submit();
  assert.equal(writes().length, 1);
  assert.equal(f.get('#event-add').disabled, true);
  const { action, request, ...args } = writes()[0];
  assert.deepEqual(args, { title: 'fixture', date: '2030-01-02', start: '09:00', end: '10:30', calendar: '' });
  f.context.window.orbit.receive({ kind: 'reply', request });
  await saving; await repeated;
  assert.deepEqual(ids.map(id => f.get(id).value), ['', '', '', '']);
  assert.equal(f.get('#event-add').disabled, false);
  fill('kept', '', '', '');
  const failing = submit(), second = writes()[1];
  assert.deepEqual([second.date, second.start, second.end], [f.context.dayKey(), '', '']);
  f.context.window.orbit.receive({ kind: 'reply', request: second.request, error: 'fixture' });
  await failing;
  assert.equal(f.get('#event-title').value, 'kept');
  assert.match(f.get('#toast').textContent, /다시 시도/);
});

test('event calendar choice appears with two targets, follows the selection, and resets when it disappears', async () => {
  const f = fixture(), submit = () => f.get('#event-form').listeners.submit({ preventDefault() {} });
  const writes = () => f.calls.filter(call => call.action === 'addEvent');
  const show = calendars => f.snapshot({ capabilities: { addEvent: true }, calendars,
    settings: { googleConnected: true, googleCalendarWrite: true } });
  const main = { id: 'a', name: '<main>', primary: true }, second = { id: 'b', name: 'second', primary: false };
  show([main]);
  assert.equal(f.get('#event-calendar-field').hidden, true);
  f.get('#event-title').value = 'fixture';
  const first = submit();
  assert.equal(writes()[0].calendar, '');
  f.context.window.orbit.receive({ kind: 'reply', request: writes()[0].request });
  await first;
  show([main, second]);
  assert.equal(f.get('#event-calendar-field').hidden, false);
  assert.match(f.get('#event-calendar').innerHTML, /&lt;main&gt; \(기본\)/);
  assert.equal(f.get('#event-calendar').value, 'a');
  await f.listeners.change[0]({ target: { id: 'event-calendar', value: 'b', matches: () => false } });
  show([main, second]);
  assert.equal(f.get('#event-calendar').value, 'b');
  f.get('#event-title').value = 'fixture';
  const chosen = submit();
  assert.equal(writes()[1].calendar, 'b');
  f.context.window.orbit.receive({ kind: 'reply', request: writes()[1].request });
  await chosen;
  show([main, { id: 'c', name: 'third', primary: false }]);
  assert.equal(f.get('#event-calendar').value, 'a');
});

test('calendar dates stay one day apart through DST and use the local date across the date line', () => {
  const declarations = source.split('\n').filter(line => /^function (dayKey|dayOrdinal|ddayDelta)\(/.test(line)).join('\n');
  for (const [zone, expected] of [['America/New_York', '2026-03-07'], ['Pacific/Kiritimati', '2026-03-08'], ['Pacific/Honolulu', '2026-03-07']]) {
    const code = declarations + '\nprocess.stdout.write(JSON.stringify([dayKey(new Date("2026-03-08T09:30:00Z")),ddayDelta("2026-03-09","2026-03-08"),ddayDelta("2026-11-02","2026-11-01")]));';
    const result = spawnSync(process.execPath, ['-e', code], { env: { ...process.env, TZ: zone }, encoding: 'utf8' });
    assert.equal(result.status, 0);
    // New York is already March 8 at this instant; Hawaii still has March 7.
    const day = zone === 'America/New_York' ? '2026-03-08' : expected;
    assert.deepEqual(JSON.parse(result.stdout), [day, 1, 1]);
  }
});

test('calendar dropdown filters by calendar and resets when that calendar disappears', () => {
  const f = fixture(), now = new Date();
  const at = hour => new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1, hour).getTime() / 1000;
  const event = (id, calendar) => ({id, title:id, calendar, start:at(9), end:at(10), allDay:false});
  const events = [event('work-a','업무'), event('home-a','개인'), event('work-b','업무')];
  f.snapshot({settings:{googleConnected:true}, events});
  const select = f.get('#calendar-filter'), list = f.get('#calendar-list');
  assert.match(select.innerHTML, /전체 캘린더 \(3\)/);
  assert.match(select.innerHTML, /value="업무">업무 \(2\)/);
  assert.match(list.innerHTML, /work-a[\s\S]*home-a/);
  f.listeners.change[0]({target:{id:'calendar-filter', value:'업무', matches:() => false}});
  assert.match(list.innerHTML, /work-a[\s\S]*work-b/);
  assert.doesNotMatch(list.innerHTML, /home-a/);
  assert.equal(String(f.get('#calendar-count').textContent), '3');
  f.snapshot({settings:{googleConnected:true}, events:[events[1]]});
  assert.equal(select.value, '');
  assert.match(list.innerHTML, /home-a/);
});

test('retired or unknown theme names fall back to Midnight', () => {
  const f = fixture();
  assert.equal(f.document.body.dataset.theme, 'cobalt');
  for (const theme of ['pearl', 'cobalt', 'sky', 'dusk']) {
    f.snapshot({theme});
    assert.equal(f.document.body.dataset.theme, theme);
  }
  f.snapshot({theme:'unknown'});
  assert.equal(f.document.body.dataset.theme, 'cobalt');
});
