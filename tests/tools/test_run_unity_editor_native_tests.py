"""Exercise licence cleanup and strict result handling without Unity or credentials."""
import base64
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET

from run_unity_editor_native_tests import PAINT_TEST, REQUIRED_TESTS, TEST_CLASS, license_serial, run_tests


class NativeEditorRunnerTests(unittest.TestCase):
    def exercise(self, fail=None):
        serial, password = 'F4-FAKE-TEST', 'fake-test-password'
        data = base64.b64encode(b'\x01\x00\x00\x00' + serial.encode()).decode()
        env = {'UNITY_LICENSE': f'<root><License><DeveloperData Value="{data}"/></License></root>',
               'UNITY_EMAIL': 'fake@example.invalid', 'UNITY_PASSWORD': password}
        calls = []
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            project = root / 'project Å with spaces'
            project.mkdir()
            output = root / 'output'

            def runner(arguments, **kwargs):
                phase = 'activation' if '-serial' in arguments else 'return' if '-returnlicense' in arguments else 'tests'
                if phase == 'tests':
                    mode = arguments[arguments.index('-testPlatform') + 1]
                    self.assertIn(mode, ('EditMode', 'PlayMode'))
                    if mode == 'PlayMode':
                        phase = 'paint'
                    self.assertEqual(arguments[arguments.index('-testFilter') + 1],
                                     PAINT_TEST if phase == 'paint' else TEST_CLASS)
                calls.append(phase)
                if phase == 'activation':
                    self.assertNotIn('-projectPath', arguments)
                    scratch = Path(arguments[arguments.index('-createProject') + 1])
                    self.assertFalse(scratch.exists())
                    self.assertTrue(Path(kwargs['cwd']).is_dir())
                    scratch.mkdir()
                elif phase == 'return':
                    self.assertNotIn('-createProject', arguments)
                    self.assertEqual(Path(arguments[arguments.index('-projectPath') + 1]), Path(kwargs['cwd']) / 'project')
                log = Path(arguments[arguments.index('-logFile') + 1])
                log.write_text(f'{serial} {password} {env["UNITY_EMAIL"]}')
                kwargs['stdout'].write(f'{serial} {password}')
                if phase in ('tests', 'paint'):
                    self.assertNotIn('-quit', arguments)
                    self.assertEqual(arguments[arguments.index('-projectPath') + 1], str(project))
                    if fail == 'timeout':
                        raise subprocess.TimeoutExpired(arguments, 1)
                    names = [PAINT_TEST] if phase == 'paint' else REQUIRED_TESTS
                    count = str(len(names))
                    document = ET.Element('test-run', result='Passed', total=count, passed=count, failed='0')
                    for name in names:
                        ET.SubElement(document, 'test-case', fullname=name, result='Passed')
                    if fail == f'missing-{phase}':
                        document.remove(document[-1])
                    if fail == f'skipped-{phase}':
                        for case in document:
                            case.set('result', 'Skipped')
                    ET.ElementTree(document).write(arguments[arguments.index('-testResults') + 1])
                return subprocess.CompletedProcess(arguments, 1 if fail == phase else 0)

            report = run_tests(Path('fake-editor'), project, output, env, runner=runner)
            for path in output.iterdir():
                text = path.read_text()
                self.assertNotIn(serial, text)
                self.assertNotIn(password, text)
                self.assertNotIn(env['UNITY_EMAIL'], text)
            self.assertEqual(json.loads((output / 'quill-editor-runner.json').read_text()), report)
            return report, calls

    def test_successful_activation_test_and_return(self):
        report, calls = self.exercise()
        self.assertTrue(report['passed'])
        self.assertEqual(calls, ['activation', 'tests', 'paint', 'return'])

    def test_failure_and_timeout_always_return_license(self):
        for failure in ['activation', 'tests', 'paint', 'return', 'timeout',
                        'missing-tests', 'skipped-tests', 'missing-paint', 'skipped-paint']:
            with self.subTest(failure=failure):
                report, calls = self.exercise(failure)
                self.assertFalse(report['passed'])
                self.assertEqual(calls[-1], 'return')
                self.assertEqual('tests' in calls, failure != 'activation')

    def test_invalid_license_rejects_without_exposing_contents(self):
        for value in ['', '<root/>', '<root><DeveloperData Value="!bad"/></root>']:
            with self.subTest(value=value), self.assertRaises(ValueError):
                license_serial({'UNITY_LICENSE': value})


if __name__ == '__main__':
    unittest.main()
