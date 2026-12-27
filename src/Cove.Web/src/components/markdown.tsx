import { useState, type ReactNode } from 'react';
import { Icon } from './icons';

/*
 * Shows what a model wrote with its formatting: headings, lists, bold, code and tables. Everything is built from text
 * nodes, so nothing a model writes can become markup. Links and images are left as the text they were typed as:
 * a model's answer can be steered by names it was shown, and a link is a way to carry data out.
 */

type Block =
  | { kind: 'heading'; level: number; text: string }
  | { kind: 'paragraph'; text: string }
  | { kind: 'list'; ordered: boolean; items: { text: string; children: Block[] }[] }
  | { kind: 'code'; text: string }
  | { kind: 'quote'; blocks: Block[] }
  | { kind: 'table'; head: string[]; rows: string[][] }
  | { kind: 'rule' };

const ITEM = /^(\s*)(?:[-*+•]|(\d{1,3})[.)])\s+(.*)$/;
const DIVIDER = /^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$/;
const cells = (line: string) =>
  line
    .trim()
    .replace(/^\||\|$/g, '')
    .split('|')
    .map((cell) => cell.trim());
const indent = (line: string) => line.length - line.trimStart().length;

export function parse(text: string): Block[] {
  const lines = text.replace(/\r\n?/g, '\n').split('\n');
  const total = lines.length;
  const line = (index: number) => lines[index] ?? '';
  const blocks: Block[] = [];
  const isTable = (index: number) =>
    line(index).includes('|') && index + 1 < total && DIVIDER.test(line(index + 1)) && line(index + 1).includes('-');
  const startsBlock = (index: number) =>
    /^\s*(```|#{1,6}\s|>)/.test(line(index)) ||
    ITEM.test(line(index)) ||
    /^\s*([-*_])\1{2,}\s*$/.test(line(index)) ||
    isTable(index);

  let at = 0;
  while (at < total) {
    const here = line(at);
    if (!here.trim()) {
      at += 1;
    } else if (/^\s*```/.test(here)) {
      const body: string[] = [];
      for (at += 1; at < total && !/^\s*```/.test(line(at)); at += 1) body.push(line(at));
      at += 1;
      blocks.push({ kind: 'code', text: body.join('\n') });
    } else if (/^\s*#{1,6}\s/.test(here)) {
      const [, marks = '#', heading = ''] = /^\s*(#{1,6})\s+(.*?)\s*#*\s*$/.exec(here) ?? [];
      blocks.push({ kind: 'heading', level: Math.min(marks.length, 3), text: heading });
      at += 1;
    } else if (/^\s*([-*_])\1{2,}\s*$/.test(here)) {
      blocks.push({ kind: 'rule' });
      at += 1;
    } else if (isTable(at)) {
      const head = cells(here);
      const rows: string[][] = [];
      for (at += 2; at < total && line(at).includes('|') && line(at).trim(); at += 1) rows.push(cells(line(at)));
      blocks.push({ kind: 'table', head, rows });
    } else if (/^\s*>/.test(here)) {
      const body: string[] = [];
      for (; at < total && /^\s*>/.test(line(at)); at += 1) body.push(line(at).replace(/^\s*>\s?/, ''));
      blocks.push({ kind: 'quote', blocks: parse(body.join('\n')) });
    } else if (ITEM.test(here)) {
      const depth = indent(here);
      const ordered = ITEM.exec(here)?.[2] !== undefined;
      const items: { text: string; children: Block[] }[] = [];
      while (at < total) {
        const match = ITEM.exec(line(at));
        if (!match || indent(line(at)) !== depth || (match[2] !== undefined) !== ordered) break;
        const item = { text: match[3] ?? '', children: [] as Block[] };
        // What is indented under an item belongs to it: more of its text, or a list inside it.
        const under: string[] = [];
        for (at += 1; at < total && line(at).trim() && indent(line(at)) > depth; at += 1) under.push(line(at));
        const first = under.findIndex((inner) => ITEM.test(inner));
        const more = first < 0 ? under : under.slice(0, first);
        if (more.length) item.text += '\n' + more.map((inner) => inner.trim()).join('\n');
        if (first >= 0) item.children = parse(under.slice(first).join('\n'));
        items.push(item);
        // One empty line between items keeps the list together.
        if (at + 1 < total && !line(at).trim() && ITEM.test(line(at + 1)) && indent(line(at + 1)) === depth) at += 1;
      }
      blocks.push({ kind: 'list', ordered, items });
    } else {
      const body = [here];
      for (at += 1; at < total && line(at).trim() && !startsBlock(at); at += 1) body.push(line(at));
      blocks.push({ kind: 'paragraph', text: body.join('\n') });
    }
  }
  return blocks;
}

/** Bold, italic and code inside a line. Anything else stays as typed. */
function inline(text: string): ReactNode[] {
  const parts: ReactNode[] = [];
  const pattern = /`([^`\n]+)`|\*\*([^\n]+?)\*\*|(?<![\w*])\*([^\s*][^*\n]*?)\*(?![\w*])/g;
  let last = 0;
  for (let match = pattern.exec(text); match; match = pattern.exec(text)) {
    if (match.index > last) parts.push(text.slice(last, match.index));
    const key = `${match.index}`;
    if (match[1] !== undefined) parts.push(<code key={key}>{match[1]}</code>);
    else if (match[2] !== undefined) parts.push(<strong key={key}>{inline(match[2])}</strong>);
    else parts.push(<em key={key}>{match[3]}</em>);
    last = match.index + match[0].length;
  }
  if (last < text.length) parts.push(text.slice(last));
  return parts;
}

function CodeBlock({ text }: { text: string }) {
  const [copied, setCopied] = useState(false);
  return (
    <div className="md-code">
      <pre>
        <code>{text}</code>
      </pre>
      <button
        type="button"
        className="chat-action"
        aria-label={copied ? 'Copied' : 'Copy code'}
        title="Copy code"
        onClick={() => {
          void navigator.clipboard?.writeText(text).then(() => {
            setCopied(true);
            setTimeout(() => setCopied(false), 2000);
          });
        }}
      >
        <Icon name={copied ? 'Check' : 'Copy'} size={15} />
      </button>
    </div>
  );
}

function render(blocks: Block[]): ReactNode[] {
  return blocks.map((block, index) => {
    switch (block.kind) {
      case 'heading': {
        // The page's own heading is level 1 and a turn has none, so an answer's headings start at 3.
        const Heading = block.level === 1 ? 'h3' : 'h4';
        return (
          <Heading key={index} className={`md-h${block.level}`}>
            {inline(block.text)}
          </Heading>
        );
      }
      case 'paragraph':
        return <p key={index}>{inline(block.text)}</p>;
      case 'list': {
        const List = block.ordered ? 'ol' : 'ul';
        return (
          <List key={index}>
            {block.items.map((item, at) => (
              <li key={at}>
                {inline(item.text)}
                {render(item.children)}
              </li>
            ))}
          </List>
        );
      }
      case 'code':
        return <CodeBlock key={index} text={block.text} />;
      case 'quote':
        return <blockquote key={index}>{render(block.blocks)}</blockquote>;
      case 'rule':
        return <hr key={index} />;
      case 'table':
        return (
          <div key={index} className="md-table">
            <table>
              <thead>
                <tr>
                  {block.head.map((cell, at) => (
                    <th key={at} scope="col">
                      {inline(cell)}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {block.rows.map((row, at) => (
                  <tr key={at}>
                    {block.head.map((_, column) => (
                      <td key={column}>{inline(row[column] ?? '')}</td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        );
    }
  });
}

export function Markdown({ text }: { text: string }) {
  return <div className="md">{render(parse(text))}</div>;
}
