from pathlib import Path
import tempfile
import unittest

from scripts.check_harness import check_links, check_repository, check_skill


class HarnessTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name).resolve()
        self.document = self.root / 'README.md'

    def links(self, text):
        self.document.write_text(text, encoding='utf-8')
        return check_links(self.document, self.root)

    def test_existing_files_directories_and_external_links(self):
        (self.root / 'a b.md').touch()
        (self.root / 'docs').mkdir()
        self.assertEqual([], self.links(
            '[file](a%20b.md#title) [dir](docs) [web](https://example.org/a) '
            '[mail](mailto:a@example.org) [section](#heading)'))

    def test_missing_file_is_reported(self):
        self.assertIn('missing link target', self.links('[broken](absent.md)')[0])

    def test_link_cannot_escape_repository(self):
        self.assertIn('escapes repository', self.links('[outside](../outside.md)')[0])

    def test_fenced_examples_are_ignored_but_following_links_checked(self):
        errors = self.links('```md\n[example](missing.md)\n```\n[real](also-missing.md)')
        self.assertEqual(1, len(errors))
        self.assertIn('also-missing.md', errors[0])

    def test_valid_skill(self):
        self.document.write_text('---\nname: sample\ndescription: Useful skill\n---\n', encoding='utf-8')
        self.assertEqual([], check_skill(self.document, 'sample'))

    def test_wrong_skill_name_and_empty_description(self):
        self.document.write_text('---\nname: wrong\ndescription: \n---\n', encoding='utf-8')
        self.assertEqual(2, len(check_skill(self.document, 'sample')))

    def test_empty_repository_reports_required_documents_and_skills(self):
        errors, count = check_repository(self.root)
        self.assertEqual(0, count)
        self.assertIn('Missing document: AGENTS.md', errors)
        self.assertIn('Missing skill: spacebattle-context', errors)


if __name__ == '__main__':
    unittest.main()
