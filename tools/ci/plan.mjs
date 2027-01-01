import { execFileSync } from 'node:child_process';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const frameworks = [
  { name: 'NUnit', key: 'nunit', runner: 'coverlet' },
  { name: 'XUnit', key: 'xunit', runner: 'coverlet' },
  { name: 'XUnit3', key: 'xunit3', runner: 'mtp' },
  { name: 'TUnit', key: 'tunit', runner: 'tunit' },
];

export const packages = [
  { name: 'saucery-core', package_id: 'Saucery.Core', root: 'src/Core/Saucery.Core', csproj: 'src/Core/Saucery.Core/Saucery.Core.csproj', tag_prefix: 'core', framework: '' },
  { name: 'saucery-nunit', package_id: 'Saucery', root: 'src/FrontEnd/Saucery', csproj: 'src/FrontEnd/Saucery/Saucery.csproj', tag_prefix: 'nunit', framework: 'NUnit' },
  { name: 'saucery-xunit', package_id: 'Saucery.XUnit', root: 'src/FrontEnd/Saucery.XUnit', csproj: 'src/FrontEnd/Saucery.XUnit/Saucery.XUnit.csproj', tag_prefix: 'xunit', framework: 'XUnit' },
  { name: 'saucery-xunit3', package_id: 'Saucery.XUnit.v3', root: 'src/FrontEnd/Saucery.XUnit3', csproj: 'src/FrontEnd/Saucery.XUnit3/Saucery.XUnit3.csproj', tag_prefix: 'xunit3', framework: 'XUnit3' },
  { name: 'saucery-tunit', package_id: 'Saucery.TUnit', root: 'src/FrontEnd/Saucery.TUnit', csproj: 'src/FrontEnd/Saucery.TUnit/Saucery.TUnit.csproj', tag_prefix: 'tunit', framework: 'TUnit' },
  { name: 'saucery-nuget', package_id: 'Saucery.NuGet', root: 'src/Tools/NuGet/Saucery.NuGet', csproj: 'src/Tools/NuGet/Saucery.NuGet/Saucery.NuGet.csproj', tag_prefix: 'saucery-nuget', framework: '' },
];

const names = packages.map(p => p.name);
const roots = [
  ...packages.map(p => p.root),
  'src/Testing/Core', 'src/Templates',
  ...frameworks.map(f => `src/Testing/${f.name}`),
  'src/Tools/NuGet/Saucery.NuGet.Tests',
];

const globallyRelevant = new Set([
  'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props',
  'Saucery.slnx', 'nuget.config', 'NuGet.Config', 'global.json',
  'package.json', 'package-lock.json', 'nx.json', '.nxignore',
  '.github/workflows/nx-pipeline.yml',
]);

function isInRoot(path, root) {
  return path === root || path.startsWith(root + '/');
}

export function isSharedChange(path) {
  if (globallyRelevant.has(path) ||
      isInRoot(path, '.github/actions') ||
      isInRoot(path, 'tools/ci')) return true;
  // Unmapped production/test paths are conservatively treated as shared.
  return path.startsWith('src/') &&
    !roots.some(root => isInRoot(path, root)) &&
    !isInRoot(path, 'src/badges') &&
    !isInRoot(path, 'src/Benchmark');
}

export function createPlan(selected) {
  const unknown = selected.filter(name => !names.includes(name));
  if (unknown.length) throw new Error(`Unknown package project(s): ${unknown.join(', ')}`);
  const selectedSet = new Set(selected);
  const chosen = packages.filter(p => selectedSet.has(p.name));
  const hasCore = selectedSet.has('saucery-core');
  const library = chosen.filter(p => p.name !== 'saucery-nuget');
  const selectedFrameworks = new Set(chosen.map(p => p.framework));
  const suites = frameworks
    .filter(f => hasCore || selectedFrameworks.has(f.name))
    .flatMap(f => [false, true].map(real => {
      const assembly = `Merlin.${f.name}${real ? '.RealDevices' : ''}`;
      const root = `src/Testing/${f.name}/${assembly}`;
      return {
        suite: `${f.key}-${real ? 'realdevice' : 'integration'}`,
        framework: f.name,
        runner: f.runner,
        root,
        csproj: `${root}/${assembly}.csproj`,
        assembly,
        excludes: `[${assembly}]Tests.*`,
        coverage_file: `cobertura.${f.key}.${real ? 'realdevice.' : ''}integration.xml`,
      };
    }));
  return {
    packages: { include: chosen },
    integration: { include: suites },
    has_packages: chosen.length > 0,
    has_library: library.length > 0,
    has_tool: selectedSet.has('saucery-nuget'),
    has_core: hasCore,
    has_integration: suites.length > 0,
    template_filter: !hasCore && library.length === 1 ? library[0].framework : '',
  };
}

function git(args, cwd) {
  return execFileSync('git', args, { cwd, encoding: 'utf8' }).trimEnd();
}

function nxProjects(args, cwd) {
  const nx = resolve(cwd, 'node_modules/nx/dist/bin/nx.js');
  const stdout = execFileSync(process.execPath, [nx, 'show', 'projects',
    '--with-target=build-package', '--json', ...args], {
    cwd, encoding: 'utf8',
    env: { ...process.env, NX_DAEMON: 'false', NX_NO_CLOUD: 'true', CI: 'true' },
  });
  const projects = JSON.parse(stdout);
  if (!Array.isArray(projects) || projects.some(p => typeof p !== 'string')) {
    throw new Error('Unexpected Nx project response');
  }
  return projects;
}

export function selectProjects({ cwd = process.cwd(), scope = 'affected', base = '', head = '' } = {}) {
  const discovered = nxProjects([], cwd);
  if (names.some(p => !discovered.includes(p)) || discovered.some(p => !names.includes(p))) {
    throw new Error(`Nx package graph does not match expected packages: ${discovered.join(', ')}`);
  }
  if (scope === 'all') return names;
  if (names.includes(scope)) return [scope];
  if (scope !== 'affected') throw new Error(`Unknown scope: ${scope}`);
  if (!base) return names; // First run/no trustworthy baseline: never omit relevant work.
  const current = head || git(['rev-parse', 'HEAD'], cwd);
  if (!/^[a-f0-9]{40,64}$/i.test(base) || !/^[a-f0-9]{40,64}$/i.test(current)) {
    throw new Error('Base and head must be commit SHAs');
  }
  try {
    execFileSync('git', ['merge-base', '--is-ancestor', base, current], { cwd, stdio: 'ignore' });
  } catch {
    // Missing or rewritten history: safely validate every package.
    return names;
  }
  if (base === current) return [];
  const files = git(['diff', '--name-only', '--no-renames', '-z', base, current], cwd)
    .split('\0').filter(Boolean);
  if (files.some(isSharedChange)) return names;
  return nxProjects(['--affected', `--base=${base}`, `--head=${current}`], cwd);
}

function selectFromEnvironment() {
  return selectProjects({
    scope: process.env.NX_SCOPE || 'affected',
    base: process.env.NX_BASE || '',
    head: process.env.NX_HEAD || '',
  });
}

// The workflow supplies the official @actions/core API via actions/github-script.
// Keep runner-managed output and summary file access inside the GitHub toolkit.
export async function runCiPlan(core, selected = selectFromEnvironment()) {
  const plan = createPlan(selected);
  for (const [key, value] of Object.entries(plan)) {
    core.setOutput(key, typeof value === 'object' ? JSON.stringify(value) : String(value));
  }
  core.info(`Affected packages: ${selected.join(', ') || '(none)'}`);
  core.info(JSON.stringify(plan, null, 2));
  await core.summary.addRaw(
    `## Nx CI plan\n\nPackages: ${plan.packages.include.map(p => p.package_id).join(', ') || 'none'}\n\nIntegration suites: ${plan.integration.include.map(s => s.suite).join(', ') || 'none'}\n`
  ).write();
  return plan;
}

// Preserve direct CLI inspection without writing to any environment-selected paths.
function main() {
  const selected = selectFromEnvironment();
  console.log(`Affected packages: ${selected.join(', ') || '(none)'}`);
  console.log(JSON.stringify(createPlan(selected), null, 2));
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) main();
