import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  chooseBaseline, createExternalPlan, frameworks,
  selectExternalFrameworks, selectFromChanges, runExternalPlan,
} from './external-plan.mjs';

test('manual selection always runs both suites for the selected framework', () => {
  for (const framework of frameworks) {
    const selected = selectExternalFrameworks({ scope: framework, base: 'not-needed' });
    assert.deepEqual(selected, [framework]);
    const plan = createExternalPlan(selected);
    assert.equal(plan.has_tests, true);
    assert.equal(plan.matrix.include.length, 2);
    assert.ok(plan.matrix.include.every(s => s.framework === framework));
    assert.deepEqual(plan.matrix.include.map(s => s.target),
      ['test-external-standard', 'test-external-realdevice']);
  }
});

test('All selects eight unique Nx targets', () => {
  const selected = selectExternalFrameworks({ scope: 'All' });
  const rows = createExternalPlan(selected).matrix.include;
  assert.equal(rows.length, 8);
  assert.equal(new Set(rows.map(s => `${s.project}:${s.target}`)).size, 8);
});

test('a change to either external suite selects its framework only', () => {
  for (const framework of frameworks) {
    for (const suffix of ['', '.RealDevices']) {
      assert.deepEqual(selectFromChanges([
        `src/Testing/${framework}/ExternalMerlin.${framework}${suffix}/Example.cs`,
      ]), [framework]);
    }
  }
});

test('external changes in two frameworks result in four jobs', () => {
  const selected = selectFromChanges([
    'src/Testing/NUnit/ExternalMerlin.NUnit/Tests.cs',
    'src/Testing/XUnit3/ExternalMerlin.XUnit3.RealDevices/Tests.cs',
    'src/Testing/NUnit/ExternalMerlin.NUnit.RealDevices/Tests.cs',
  ]);
  assert.deepEqual(selected, ['NUnit', 'XUnit3']);
  assert.equal(createExternalPlan(selected).matrix.include.length, 4);
});

test('internal tests, local package source and documentation do not select external suites', () => {
  const selected = selectFromChanges([
    'src/Testing/TUnit/Merlin.TUnit/Tests.cs',
    'src/FrontEnd/Saucery/Saucery.cs',
    'src/Testing/XUnit/ExternalMerlin.XUnitExtra/Tests.cs',
    'README.md',
  ]);
  assert.deepEqual(createExternalPlan(selected), { matrix: { include: [] }, has_tests: false });
});

test('a changed framework Nx project selects only that framework', () => {
  assert.deepEqual(selectFromChanges(['src/Testing/TUnit/project.json']), ['TUnit']);
});

test('shared workflow, action, package version and build configuration changes select all', () => {
  for (const path of [
    '.github/workflows/nx-external-pipeline.yml', '.github/actions/setup-dotnet/action.yml',
    'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props',
    'package-lock.json', 'nx.json', '.nxignore', 'nuget.config',
    'tools/ci/external-plan.mjs', 'tools/ci/external-plan.test.mjs',
  ]) {
    assert.deepEqual(selectFromChanges([path]), frameworks);
  }
});

test('first automatic run selects all frameworks', () => {
  assert.deepEqual(selectExternalFrameworks({ scope: 'affected' }), frameworks);
});

test('manual, failed, cancelled and current runs cannot advance the automatic baseline', () => {
  const runs = [
    { id: 5, event: 'schedule', conclusion: 'success', head_sha: 'current' },
    { id: 4, event: 'workflow_dispatch', conclusion: 'success', head_sha: 'manual' },
    { id: 3, event: 'push', conclusion: 'failure', head_sha: 'failed' },
    { id: 2, event: 'schedule', conclusion: 'cancelled', head_sha: 'cancelled' },
    { id: 1, event: 'push', conclusion: 'success', head_sha: 'previous' },
  ];
  assert.equal(chooseBaseline(runs, 5), 'previous');
  assert.equal(chooseBaseline(runs.slice(0, 4), 5), '');
});

test('unknown manual framework and malformed commit SHAs are rejected', () => {
  assert.throws(() => selectExternalFrameworks({ scope: 'unknown' }), /Unknown external framework/);
  assert.throws(() => createExternalPlan(['unknown']), /Unknown external framework/);
  assert.throws(() => selectExternalFrameworks({ base: '--bad', head: 'a'.repeat(40) }), /commit SHAs/);
});

test('duplicate framework selections cannot duplicate suites', () => {
  assert.equal(createExternalPlan(['NUnit', 'NUnit']).matrix.include.length, 2);
});

test('workflow receives a serialised matrix and has_tests output', async () => {
  const outputs = new Map();
  const logs = [];
  const summaries = [];
  const core = {
    setOutput: (key, value) => outputs.set(key, value),
    info: message => logs.push(message),
    summary: {
      addRaw: message => ({
        write: async () => {
          summaries.push(message);
        },
      }),
    },
  };
  const plan = await runExternalPlan(core, ['TUnit']);
  assert.equal(outputs.get('matrix'), JSON.stringify(plan.matrix));
  assert.equal(outputs.get('has_tests'), 'true');
  await runExternalPlan(core, []);
  assert.equal(outputs.get('has_tests'), 'false');
  assert.ok(logs.length > 0);
  assert.equal(summaries.length, 2);
  assert.match(summaries[0], /TUnit/);
});
