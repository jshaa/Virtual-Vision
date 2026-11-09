"""Converts a Markdown document to a standalone HTML page for the install's docs folder.

Usage: python -I md2html.py <input.md> <output.html> <title>
Needs the 'markdown' package. Links to other .md files are pointed at their .html copies.
"""
import html
import re
import sys

import markdown

STYLE = """
body { font-family: 'Segoe UI', 'Malgun Gothic', sans-serif; max-width: 980px; margin: 24px auto; padding: 0 16px;
       color: #2d343e; line-height: 1.6; }
h1, h2, h3 { line-height: 1.3; }
h2 { border-bottom: 1px solid #d5d9df; padding-bottom: 4px; margin-top: 32px; }
code { font-family: Consolas, 'Malgun Gothic', monospace; background: #f3f4f6; padding: 1px 4px; border-radius: 3px; }
pre { background: #f3f4f6; padding: 12px; overflow-x: auto; border-radius: 4px; }
pre code { padding: 0; }
table { border-collapse: collapse; margin: 12px 0; }
th, td { border: 1px solid #d5d9df; padding: 6px 10px; vertical-align: top; text-align: left; }
th { background: #f3f4f6; }
a { color: #2176d6; }
"""


def main():
    source, target, title = sys.argv[1], sys.argv[2], sys.argv[3]
    text = open(source, encoding='utf-8').read()
    body = markdown.markdown(text, extensions=['tables', 'fenced_code', 'sane_lists'])
    body = re.sub(r'href="([^":#]+)\.md(#[^"]*)?"', lambda m: f'href="{m.group(1)}.html{m.group(2) or ""}"', body)
    page = (
        '<!doctype html>\n<html><head><meta charset="utf-8">'
        f'<meta name="viewport" content="width=device-width, initial-scale=1"><title>{html.escape(title)}</title>'
        f'<style>{STYLE}</style></head><body>\n{body}\n</body></html>\n'
    )
    open(target, 'w', encoding='utf-8', newline='\n').write(page)


main()
