"""Check repository documentation without network access or third-party packages."""

from pathlib import Path
import re
from urllib.parse import unquote, urlsplit


REQUIRED = (
    'AGENTS.md', 'README.md', 'ROADMAP.md', 'DECISIONS.md',
    'documentation/README.md', 'documentation/PROJECT_SPEC.md',
    'documentation/PROJECT_MAP.md', 'documentation/CONTRACTS.md',
    'documentation/CURRENT_STATE.md', 'documentation/TESTING.md',
    'documentation/REQUIREMENTS_POLICY.md', 'documentation/CONTEXT_POLICY.md',
    'documentation/context/current.md',
    'documentation/context/HANDOFF_TEMPLATE.md',
)
SKILLS = ('context', 'testing', 'ioc-scopes', 'server-contracts', 'solid-review')


def prose(text):
    """Omit fenced examples from link checking."""
    fence = None
    for line in text.splitlines():
        marker = re.match(r'^\s*(`{3,}|~{3,})', line)
        if marker:
            token = marker.group(1)
            if fence is None:
                fence = token
            elif token[0] == fence[0] and len(token) >= len(fence):
                fence = None
            continue
        if fence is None:
            yield line


def check_links(path, root):
    errors = []
    for line in prose(path.read_text(encoding='utf-8-sig')):
        for match in re.finditer(r'!?\[[^\]]*\]\((<[^>]+>|[^)]+)\)', line):
            raw = match.group(1)
            target = raw[1:raw.index('>')] if raw.startswith('<') else raw.split()[0]
            if target.startswith(('#', '//')):
                continue
            parts = urlsplit(target)
            if parts.scheme in ('http', 'https', 'mailto'):
                continue
            if parts.scheme:
                errors.append(f'{path.relative_to(root)}: unsupported local link {target}')
                continue
            resolved = (path.parent / unquote(parts.path)).resolve()
            if not resolved.is_relative_to(root.resolve()):
                errors.append(f'{path.relative_to(root)}: link escapes repository: {target}')
            elif not resolved.exists():
                errors.append(f'{path.relative_to(root)}: missing link target: {target}')
    return errors


def check_skill(path, expected_name):
    if not path.is_file():
        return [f'Missing skill: {expected_name}']
    text = path.read_text(encoding='utf-8-sig')
    header = re.match(r'\A---\r?\n(.*?)\r?\n---(?:\r?\n|$)', text, re.S)
    if not header:
        return [f'{expected_name}: missing front matter']
    fields = dict(re.findall(r'^([a-z]+):\s*([^\r\n]*)', header.group(1), re.M))
    errors = []
    if fields.get('name') != expected_name:
        errors.append(f'{expected_name}: name does not match directory')
    if not fields.get('description', '').strip():
        errors.append(f'{expected_name}: description is required')
    return errors


def check_repository(root):
    root = root.resolve()
    errors = [f'Missing document: {name}' for name in REQUIRED if not (root / name).is_file()]
    documents = {root / name for name in REQUIRED if (root / name).is_file()}
    for folder in ('documentation', 'skills'):
        documents.update((root / folder).rglob('*.md'))
    for path in sorted(documents):
        errors.extend(check_links(path, root))
    for suffix in SKILLS:
        name = f'spacebattle-{suffix}'
        errors.extend(check_skill(root / 'skills' / name / 'SKILL.md', name))
    return errors, len(documents)


if __name__ == '__main__':
    problems, count = check_repository(Path(__file__).resolve().parents[1])
    for problem in problems:
        print(problem)
    print(f'{count} Markdown files, {len(SKILLS)} skills, {len(problems)} errors')
    raise SystemExit(bool(problems))
