import contextlib
import io
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import check_public


class GateTests(unittest.TestCase):
    def test_patterns_and_placeholders(self):
        samples = {
            'snowflake': '1' * 18,
            'token': 'gh' + 'p_' + 'x' * 36,
            'query-secret': '?token=' + 'x' * 12,
            'email': 'private' + '@example.org',
            'local-path': 'C:' + '/Users/' + 'person/',
        }
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            path = root / 'sample.txt'
            for name, value in samples.items():
                with self.subTest(rule=name):
                    path.write_text(value, encoding='utf-8')
                    with contextlib.redirect_stdout(io.StringIO()) as output:
                        self.assertEqual(check_public.check([path], root), 1)
                    self.assertIn(':' + name + ':', output.getvalue())
                    self.assertNotIn(value, output.getvalue())
            path.write_text('<DISCORD_ID> <TOKEN> <HOME> <EMAIL>', encoding='utf-8')
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(check_public.check([path], root), 0)

    def test_classification_missing(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / 'sample.md'
            path.write_text('# Title\n', encoding='utf-8')
            with contextlib.redirect_stdout(io.StringIO()) as output:
                self.assertEqual(check_public.check([path], temp), 1)
            self.assertIn('classification missing', output.getvalue())

    def test_classification_variants(self):
        cases = [
            ('# T\n\nclassification: [ATTN-PUBLIC]\n', 0, ''),
            ('# T\nclassification: [ATTN-PROTECTED]\n', 1, 'not publishable'),
            ('# T\nclassification: [ATTN-PUBLIC, ATTN-PRIVATE]\n', 1, 'not publishable'),
            ('# T\nclassification: [BOGUS]\n', 1, 'unknown label BOGUS'),
            ('# T\nclassification: [ATTN-PUBLIC]\nclassification: [ATTN-PUBLIC]\n', 1, 'multiple classification lines'),
            ('# T\nclassification: [ATTN-PUBLIC]\n## Body\nclassification: [ATTN-CRITICAL]\n', 0, ''),
            ('---\nclassification: [ATTN-PUBLIC]\n---\n', 0, ''),
        ]
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / 'sample.md'
            for content, expected, message in cases:
                with self.subTest(content=content):
                    path.write_text(content, encoding='utf-8')
                    with contextlib.redirect_stdout(io.StringIO()) as output:
                        self.assertEqual(check_public.check([path], temp), expected)
                    self.assertIn(message, output.getvalue())

    def test_history(self):
        import subprocess
        with tempfile.TemporaryDirectory() as temp:
            def git(*args):
                return subprocess.run(['git', *args], cwd=temp, check=True, capture_output=True)
            git('init', '-q')
            git('config', 'user.name', 'Test')
            git('config', 'user.email', 'test@users.noreply.github.com')
            path = Path(temp) / 'sample.txt'
            path.write_text('safe\n', encoding='utf-8')
            git('add', 'sample.txt')
            git('commit', '-qm', 'clean')
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(check_public.check_history(temp), 0)
            path.write_text('1' * 18, encoding='utf-8')
            git('commit', '-qam', 'old')
            path.write_text('safe again\n', encoding='utf-8')
            git('commit', '-qam', 'removed')
            with contextlib.redirect_stdout(io.StringIO()) as output:
                self.assertEqual(check_public.check_history(temp), 1)
            self.assertIn(':sample.txt:1:snowflake', output.getvalue())
            git('config', 'user.email', 'private' + '@example.org')
            git('commit', '--allow-empty', '-qm', 'identity')
            with contextlib.redirect_stdout(io.StringIO()) as output:
                self.assertEqual(check_public.check_history(temp), 1)
            self.assertIn('non-noreply', output.getvalue())

    def test_history_allowlist_and_env_denylist(self):
        import os
        import subprocess
        with tempfile.TemporaryDirectory() as temp:
            def git(*args):
                return subprocess.run(['git', *args], cwd=temp, check=True, capture_output=True, text=True).stdout
            git('init', '-q')
            git('config', 'user.name', 'Test')
            git('config', 'user.email', 'test@users.noreply.github.com')
            path = Path(temp) / 'sample.txt'
            path.write_text('hello Zorblax\n', encoding='utf-8')
            git('add', 'sample.txt')
            git('commit', '-qm', 'old')
            blob = git('rev-parse', 'HEAD:sample.txt').strip()
            path.write_text('hello\n', encoding='utf-8')
            git('commit', '-qam', 'fixed')
            os.environ['XRAYPRO_DENYLIST'] = 'Zorblax\n'
            try:
                self.assertIn('Zorblax', check_public.deny_words(Path(temp)))
                with contextlib.redirect_stdout(io.StringIO()) as output:
                    self.assertEqual(check_public.check_history(temp), 1)
                self.assertIn(f'sample.txt:1:deny: [masked] (blob {blob})', output.getvalue())
                allow = Path(temp) / 'tools' / 'sanitize'
                allow.mkdir(parents=True)
                (allow / 'history-allowlist.txt').write_text(f'{blob}:1:deny  # accepted old blob\n', encoding='utf-8')
                with contextlib.redirect_stdout(io.StringIO()) as output:
                    self.assertEqual(check_public.check_history(temp), 0, output.getvalue())
                (allow / 'history-allowlist.txt').write_text(f'{blob}:1:deny  # accepted\n{"0" * 40}:1:deny  # stale\n', encoding='utf-8')
                with contextlib.redirect_stdout(io.StringIO()) as output:
                    self.assertEqual(check_public.check_history(temp), 1)
                self.assertIn('stale entry', output.getvalue())
                (allow / 'history-allowlist.txt').write_text(f'{blob}:1:deny\n', encoding='utf-8')
                with self.assertRaises(ValueError):
                    check_public.history_allowances(Path(temp))
            finally:
                del os.environ['XRAYPRO_DENYLIST']

    def test_forbidden_names(self):
        for name in ('.env', 'prod.env', 'auth.json', 'x.pem', 'x.key', 'config.yaml'):
            with self.subTest(name=name):
                self.assertTrue(check_public.forbidden(Path(name)))
        self.assertFalse(check_public.forbidden(Path('tools/sanitize/tests/config.yaml')))
        self.assertFalse(check_public.forbidden(Path('example.txt')))

    def test_repository_gate(self):
        import subprocess
        result = subprocess.run([sys.executable, str(check_public.ROOT / 'tools/sanitize/check_public.py')], cwd=check_public.ROOT, capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)


if __name__ == '__main__':
    unittest.main()
