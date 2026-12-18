"""Keep all production Unity Library saves and restores on one explicit boundary."""
from pathlib import Path

import yaml


def main():
    root = Path(__file__).resolve().parents[2]
    entries = ('PackageCache/', 'DataStore/', 'ArtifactDB', 'SourceAssetDB',
               'ShaderCache/', 'ShaderCache.db')
    configurations = 0
    editor_caches = 0
    for name in ('ci-engine.yml', 'ci-engine-android.yml', 'ci-ios.yml'):
        workflow = yaml.safe_load((root / '.github/workflows' / name).read_text())
        for job_name, job in workflow['jobs'].items():
            operations = {}
            for step in job.get('steps', []):
                settings = step.get('with', {})
                key = settings.get('key', '')
                if key.startswith('UnityBee-'):
                    assert (name, job_name) == ('ci-engine.yml', 'unity-android-quest-player-build')
                    assert step['if'] == "inputs.editor_only && steps.cache_unity_android_quest_shell.outputs.cache-hit != 'true'"
                    assert step['uses'].startswith('actions/cache@') and 'restore-keys' not in settings
                    root_path = '.ci-workspace/unity-android-openxr-quest/Library/Bee/'
                    allowed = ('artifacts/Android/', 'artifacts/Android_CodeGen/',
                               'TundraBuildState.state', 'TundraBuildState.state.map',
                               'tundra.digestcache', 'tundra.scancache')
                    assert settings['path'].splitlines() == [f'{root_path}{p}' for p in allowed]
                    editor_caches += 1
                if not key.startswith('UnityLibrary-'):
                    continue
                assert key.startswith('UnityLibrary-allowlist-v1-'), (name, job_name, key)
                paths = settings['path'].splitlines()
                library = paths[0].split('/Library/')[0] + '/Library/'
                assert paths == [f'{library}{entry}' for entry in entries], (name, job_name, paths)
                assert all(line.startswith('UnityLibrary-allowlist-v1-')
                           for line in settings.get('restore-keys', '').splitlines())
                action = step['uses'].split('@')[0]
                assert action in ('actions/cache/restore', 'actions/cache/save'), action
                operations.setdefault(key, {})[action] = paths
            for key, actions in operations.items():
                assert set(actions) == {'actions/cache/restore', 'actions/cache/save'}, (job_name, key)
                assert actions['actions/cache/restore'] == actions['actions/cache/save']
                configurations += 1
    assert configurations == 8, configurations
    assert editor_caches == 1, editor_caches
    print(f'Unity Library allowlist verified for {configurations} production cache configurations')


if __name__ == '__main__':
    main()
