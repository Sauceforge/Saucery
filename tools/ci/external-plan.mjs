import { execFileSync } from 'node:child_process';

export const frameworks = ['NUnit', 'TUnit', 'XUnit', 'XUnit3'];

const sharedFiles = new Set([
  '.github/workflows/nx-external-pipeline.yml',
  'tools/ci/external-plan.mjs',
  'tools/ci/external-plan.test.mjs',
  'nx.json', '.nxignore', 'package.json', 'package-lock.json',
  'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props',
  'nuget.config', 'NuGet.Config', 'global.json',
]);

function isSharedChange(path) {
  return sharedFiles.has(path) || path.startsWith('.github/actions/');
}

function isFrameworkChange(path, framework) {
  const root = `src/Testing/${framework}`;
  const standard = `${root}/ExternalMerlin.${framework}`;
  return path === `${root}/project.json` ||
    path.startsWith(`${standard}/`) ||
    path.startsWith(`${standard}.RealDevices/`);
}

export function chooseBaseline(runs, currentRunId) {
  const prior = runs.find(run =>
    run.id !== currentRunId &&
    run.conclusion === 'success' &&
    ['push', 'schedule'].includes(run.event)
  );
  return prior?.head_sha || '';
}

export function selectFromChanges(paths) {
  if (paths.some(isSharedChange)) return [...frameworks];
  return frameworks.filter(framework =>
    paths.some(path => isFrameworkChange(path, framework))
  );
}

export function selectExternalFrameworks({
  cwd = process.cwd(), scope = 'affected', base = '', head = '',
} = {}) {
  if (scope === 'All') return [...frameworks];
  if (frameworks.includes(scope)) return [scope];
  if (scope !== 'affected') throw new Error(`Unknown external framework: ${scope}`);

  // On a new branch/workflow, or after unavailable/rewritten history, fail open
  // to every framework so a required external suite cannot silently be omitted.
  if (!base) return [...frameworks];
  const current = head || execFileSync('git', ['rev-parse', 'HEAD'], {
    cwd, encoding: 'utf8',
  }).trim();
  const isSha = value => /^(?:[a-f0-9]{40}|[a-f0-9]{64})$/i.test(value);
  if (!isSha(base) || !isSha(current)) {
    throw new Error('Base and head must be commit SHAs');
  }

  try {
    execFileSync('git', ['merge-base', '--is-ancestor', base, current], {
      cwd, stdio: 'ignore',
    });
  } catch {
    return [...frameworks];
  }

  if (base === current) return [];
  const paths = execFileSync('git', [
    'diff', '--name-only', '--no-renames', '-z', base, current, '--',
  ], { cwd, encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 })
    .split('\0').filter(Boolean);
  return selectFromChanges(paths);
}

export function createExternalPlan(selected) {
  const unknown = selected.filter(framework => !frameworks.includes(framework));
  if (unknown.length) throw new Error(`Unknown external framework: ${unknown.join(', ')}`);

  const include = frameworks.filter(framework => selected.includes(framework))
    .flatMap(framework => [
      {
        framework,
        project: `saucery-${framework.toLowerCase()}-tests`,
        suite: 'Integration',
        target: 'test-external-standard',
      },
      {
        framework,
        project: `saucery-${framework.toLowerCase()}-tests`,
        suite: 'Real Devices',
        target: 'test-external-realdevice',
      },
    ]);
  return { matrix: { include }, has_tests: include.length > 0 };
}

export async function runExternalPlan(core, selected = selectExternalFrameworks({
  scope: process.env.EXTERNAL_SCOPE || 'affected',
  base: process.env.NX_BASE || '',
  head: process.env.NX_HEAD || '',
})) {
  const plan = createExternalPlan(selected);
  core.setOutput('matrix', JSON.stringify(plan.matrix));
  core.setOutput('has_tests', String(plan.has_tests));
  core.info(`External frameworks: ${selected.join(', ') || '(none)'}`);
  core.info(JSON.stringify(plan, null, 2));
  await core.summary.addRaw(
    `## Nx external test plan\n\nFrameworks: ${selected.join(', ') || 'none'}\n\nSuites: ${plan.matrix.include.length}\n`
  ).write();
  return plan;
}
