/**
 * The text of a contract as it prints (shared/contracts.ts): the titles centered, the paragraphs
 * justified, **x** in bold. Used by the prints of the sale and of the order and by the preview of
 * the editor (/settings/contracts).
 */
import { Fragment } from 'react';
import { cn } from '@/lib/utils';
import { contractBlocks, contractRuns } from '@/shared/contracts';

function Runs({ text }: { text: string }) {
  return (
    <>
      {contractRuns(text).map((run, index) =>
        run.bold ? (
          <strong key={index} className="font-semibold">
            {run.text}
          </strong>
        ) : (
          <Fragment key={index}>{run.text}</Fragment>
        ),
      )}
    </>
  );
}

export function ContractText({ body, className }: { body: string; className?: string }) {
  return (
    <div className={cn('space-y-2 text-justify', className)}>
      {contractBlocks(body).map((block, index) =>
        block.kind === 'title' ? (
          <h2 key={index} className="pt-1 text-center text-sm font-bold uppercase">
            <Runs text={block.text} />
          </h2>
        ) : (
          <p key={index} className="whitespace-pre-line">
            <Runs text={block.text} />
          </p>
        ),
      )}
    </div>
  );
}

/**
 * The contract on a page of its own of a print (A4): its title, the reference of the document,
 * the text and the lines of the signatures of the company and of the customer.
 */
export function PrintedContract({ name, body, reference, company, customer }: { name: string; body: string; reference: string; company: string; customer: string }) {
  return (
    <section className="mt-10 border-t border-dashed border-black/40 pt-6 break-before-page print:mt-0 print:border-0 print:pt-0">
      <header className="border-b-2 border-black pb-2 text-center">
        <div className="text-lg font-bold">{name}</div>
        <div>{reference}</div>
      </header>
      <ContractText body={body} className="mt-3" />
      <footer className="mt-16 grid grid-cols-2 gap-16 text-center break-inside-avoid">
        <div className="border-t border-black pt-1">{company}</div>
        <div className="border-t border-black pt-1">{customer}</div>
      </footer>
    </section>
  );
}
