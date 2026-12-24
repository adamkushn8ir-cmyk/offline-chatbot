import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { beforeEach, describe, expect, it } from 'vitest';
import type { Citation } from '../../../core/api/api.models';
import { CitationList } from './citation-list';

function citation(overrides: Partial<Citation> = {}): Citation {
  return {
    datasetId: 'dataset-1',
    datasetName: 'Expenses',
    documentId: 'document-1',
    chunkId: 'chunk-1',
    sourceFile: 'expenses.csv',
    rowNumber: 3,
    excerpt: 'Category: Utilities; Merchant: City Power; Amount: 143.55',
    display: 'expenses.csv - Row 3',
    ...overrides,
  };
}

describe('CitationList', () => {
  let fixture: ComponentFixture<CitationList>;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection()],
      imports: [CitationList],
    });

    fixture = TestBed.createComponent(CitationList);
  });

  it('renders nothing at all when the answer cited nothing', async () => {
    // An answer with no retrieved context must show no sources section - not an empty one, which
    // would read as "sources were found but are hidden".
    fixture.componentRef.setInput('citations', []);
    await fixture.whenStable();

    expect(fixture.nativeElement.textContent.trim()).toBe('');
  });

  it('shows one entry per retrieved passage, labelled with its exact location', async () => {
    fixture.componentRef.setInput('citations', [
      citation(),
      citation({ chunkId: 'chunk-2', rowNumber: 7, display: 'expenses.csv - Row 7' }),
    ]);
    await fixture.whenStable();

    const entries: HTMLElement[] = Array.from(fixture.nativeElement.querySelectorAll('.citation'));
    expect(entries).toHaveLength(2);

    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('expenses.csv - Row 3');
    expect(text).toContain('expenses.csv - Row 7');
    expect(text).toContain('Expenses');
  });

  it('names each file when an answer draws on more than one', async () => {
    fixture.componentRef.setInput('citations', [
      citation(),
      citation({ chunkId: 'chunk-2', datasetName: 'Lease', display: 'lease.md - Deposit' }),
    ]);
    await fixture.whenStable();

    const names = Array.from(
      fixture.nativeElement.querySelectorAll('.citation__dataset') as NodeListOf<HTMLElement>,
      (element) => element.textContent,
    );
    expect(names).toEqual(['Expenses', 'Lease']);
  });

  it('reveals the original excerpt only when asked, so a claim can be checked', async () => {
    fixture.componentRef.setInput('citations', [citation()]);
    await fixture.whenStable();

    expect(fixture.nativeElement.querySelector('.citation__excerpt')).toBeNull();

    const toggle = fixture.nativeElement.querySelector('.citation__toggle') as HTMLButtonElement;
    toggle.click();
    await fixture.whenStable();

    const excerpt = fixture.nativeElement.querySelector('.citation__excerpt') as HTMLElement;
    expect(excerpt.textContent).toContain('143.55');
  });

  it('renders the excerpt as text, never as markup', async () => {
    // Imported content is untrusted. Angular interpolation escapes it; this test is what stops a
    // future refactor to innerHTML from going unnoticed.
    fixture.componentRef.setInput('citations', [
      citation({ excerpt: '<img src=x onerror="alert(1)">' }),
    ]);
    await fixture.whenStable();

    (fixture.nativeElement.querySelector('.citation__toggle') as HTMLButtonElement).click();
    await fixture.whenStable();

    const excerpt = fixture.nativeElement.querySelector('.citation__excerpt') as HTMLElement;
    expect(excerpt.querySelector('img')).toBeNull();
    expect(excerpt.textContent).toContain('<img src=x');
  });
});
