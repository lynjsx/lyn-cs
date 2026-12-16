// End-to-end real browser runtime hydration, Drag-and-Drop, RPC validation, and security test against a live Lyn C# server.
// Usage: node test/node_e2e_test.mjs http://127.0.0.1:<port>
import assert from 'node:assert/strict';
import { loadPage, settle } from './dom_shim.mjs';

const baseUrl = process.argv[2];
if (!baseUrl) {
  console.error('Usage: node test/node_e2e_test.mjs <baseUrl>');
  process.exit(2);
}

async function run() {
  const { root, doc } = await loadPage(baseUrl, '/');

  // 1. Initial TaskBoard rendered via SSR + hydrated with __lyn and __pe.cs
  const findCol = col => root.querySelectorAll('div').find(d => d.getAttribute('data-col') === col);
  const todoCol = findCol('todo');
  const doneCol = findCol('done');
  assert.ok(todoCol && doneCol, 'todo and done columns must exist');
  const card3 = todoCol.querySelectorAll('div').find(d => d.getAttribute('data-task-id') === '3');
  assert.ok(card3, 'task #3 must start in todo column');

  // 2. HTML5 Drag-and-Drop: drag card #3 from todo -> done (triggers moveTask RPC + reactive re-render!)
  const dtStore = {};
  const dt = { setData: (k, v) => { dtStore[k] = String(v); }, getData: k => dtStore[k] || '' };
  await card3.dispatchEvent({ type: 'dragstart', dataTransfer: dt });
  await doneCol.dispatchEvent({ type: 'dragover', dataTransfer: dt, preventDefault() {} });
  await doneCol.dispatchEvent({ type: 'drop', dataTransfer: dt, preventDefault() {} });
  await settle(100);

  const todoAfter = findCol('todo');
  const doneAfter = findCol('done');
  assert.equal(todoAfter.querySelectorAll('div').find(d => d.getAttribute('data-task-id') === '3'), undefined, 'task #3 must leave todo');
  assert.ok(doneAfter.querySelectorAll('div').find(d => d.getAttribute('data-task-id') === '3'), 'task #3 must move to done');

  // 3. Submit empty task -> validation error 422 -> fieldErrors(err) renders in UI!
  const addBtn = root.querySelectorAll('button').find(b => b.textContent.trim() === 'Add Task');
  assert.ok(addBtn, 'Add Task button must exist');
  await addBtn.dispatchEvent({ type: 'click' });
  await settle(100);
  assert.ok(root.textContent.includes('title field is required'), 'Validation fieldError must appear in DOM, got: ' + root.textContent);

  // 4. Type a valid task and submit -> updates tasks + reactive Page.title!
  const input = root.querySelector('input');
  input.value = 'Conquer Lyn C#';
  input.setAttribute('value', 'Conquer Lyn C#');
  await input.dispatchEvent({ type: 'input' });
  await addBtn.dispatchEvent({ type: 'click' });
  await settle(100);
  assert.ok(root.textContent.includes('Conquer Lyn C#'), 'New task must render in DOM');
  assert.ok(doc.title.includes('(4)'), 'Reactive Page.title must update to (4), got: ' + doc.title);

  // 5. Security: permission="tasks.delete" must never leak into rendered HTML attributes!
  const allButtons = root.querySelectorAll('button');
  for (const b of allButtons) {
    assert.equal(b.getAttribute('permission'), null, 'permission attribute must never leak into DOM');
  }

  console.log('NODE LIVE HYDRATION + HTML5 DND + 422 FIELDERRORS + REACTIVE TITLE + RBAC SECURITY PASSED!');
  // Live polling timers would keep Node running after the checks: end here so the caller never waits on them
  process.exit(0);
  process.exit(0);
}

run().catch(err => {
  console.error(err);
  process.exit(1);
});
