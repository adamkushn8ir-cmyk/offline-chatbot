/** One row an answer was worked out from, as its cells in column order. */
export interface AnswerRow {
  readonly number: string;
  readonly cells: readonly string[];
}

/** One group of rows in a breakdown, with how long its bar is against the longest. */
export interface AnswerGroup {
  readonly label: string;
  readonly figure: string;
  readonly rows: string;
  /** 0 to 1. */
  readonly share: number;
  /** The group a "what did I spend the most on?" answer names. */
  readonly named: boolean;
}

/** An answer split into the parts the transcript draws differently. */
export interface AnswerLayout {
  /** The opening line, cut around its figure so the figure can be marked. */
  readonly before: string;
  readonly figure: string;
  readonly after: string;
  /** Everything else that is prose. */
  readonly text: string;
  readonly columns: readonly string[];
  readonly rows: readonly AnswerRow[];
  /** A figure for each category, merchant or month. Empty when the answer lists rows instead. */
  readonly groups: readonly AnswerGroup[];
}

const ROW = /^- Row (\d+): (.+)$/;
/** "- Groceries: £196.96 (3 rows)" */
const GROUP = /^- (.+): (-?[^\s\d]{0,3}\d[\d,]*(?:\.\d+)?) \((\d[\d,]* rows?)\)$/;
/** What a breakdown's opening line concludes: a figure, a group's name, "234.71 lower". */
const CONCLUSION = /(?<=: )[^(]+?(?= \(| from |$)/;

function amount(figure: string): number {
  return Math.abs(Number(figure.replace(/[^\d.]/g, '')));
}

/** Lays out an answer that gives a figure for each of several groups, or null when it is not one. */
function layOutGroups(lines: readonly string[]): AnswerLayout | null {
  const prose: string[] = [];
  const found: { label: string; figure: string; rows: string }[] = [];

  for (const line of lines) {
    const match = GROUP.exec(line);

    if (match === null) {
      prose.push(line);
    } else {
      found.push({ label: match[1]!, figure: match[2]!, rows: match[3]! });
    }
  }

  if (found.length === 0) {
    return null;
  }

  const lead = prose[0] ?? '';
  const concluded = CONCLUSION.exec(lead);
  const start = concluded?.index ?? lead.length;
  const figure = concluded?.[0] ?? '';
  const longest = Math.max(...found.map((group) => amount(group.figure)));

  return {
    before: lead.slice(0, start),
    figure,
    after: lead.slice(start + figure.length),
    text: prose.slice(1).filter((line) => line.trim().length > 0).join('\n'),
    columns: [],
    rows: [],
    groups: found.map((group) => ({
      ...group,
      share: longest === 0 ? 0 : amount(group.figure) / longest,
      named: group.label === figure,
    })),
  };
}
/** The figure follows the column's name, which may hold digits of its own: "Total Q1 sales: 500". */
const FIGURE = /(?<=^|: )-?[^\s\d]{0,3}\d[\d,]*(?:\.\d+)?/;

/** "Date: 2026-01-04; Amount: 84.21" as pairs, or null when it is not written that way. */
function pairs(text: string): [string, string][] | null {
  const cells: [string, string][] = [];

  for (const part of text.split('; ')) {
    const colon = part.indexOf(': ');

    if (colon < 1) {
      return null;
    }

    cells.push([part.slice(0, colon), part.slice(colon + 2)]);
  }

  return cells;
}

/**
 * Lays out an answer that lists the rows it counted, or gives a figure for each group of them.
 *
 * Returns null for anything else, and for rows that do not all share the same columns: a value that
 * contains "; " would otherwise land in the wrong column, and the plain text is always right.
 */
export function layOutAnswer(content: string): AnswerLayout | null {
  const prose: string[] = [];
  const rest: string[] = [];
  const rows: AnswerRow[] = [];
  let columns: string[] = [];

  for (const line of content.split('\n')) {
    const match = ROW.exec(line);

    if (match === null) {
      // What follows the rows is about the rows, so it is read straight after them.
      (rows.length === 0 ? prose : rest).push(line);
      continue;
    }

    const cells = pairs(match[2]!);

    if (cells === null) {
      return null;
    }

    const names = cells.map(([name]) => name);

    if (rows.length === 0) {
      columns = names;
    } else if (names.join('\n') !== columns.join('\n')) {
      return null;
    }

    rows.push({ number: match[1]!, cells: cells.map(([, value]) => value) });
  }

  if (rows.length === 0) {
    return layOutGroups(content.split('\n'));
  }

  const lead = prose[0] ?? '';
  const found = FIGURE.exec(lead);
  const start = found?.index ?? lead.length;
  const figure = found?.[0] ?? '';

  return {
    before: lead.slice(0, start),
    figure,
    after: lead.slice(start + figure.length),
    text: [...rest, ...prose.slice(1)].filter((line) => line.trim().length > 0).join('\n'),
    columns,
    rows,
    groups: [],
  };
}
