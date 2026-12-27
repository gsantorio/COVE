import { Fragment } from 'react';

/** A word longer than this may be wider than a narrow cell, so it is left free to break where it must. */
const LONG = 24;

/** Text that breaks between words only: "quantum-safe" and "app-payroll-01" move to the next line whole. */
export const Unbroken = ({ text }: { text: string }) =>
  text.split(/(\S*-\S*)/).map((part, index) =>
    index % 2 && part.length <= LONG ? (
      <span key={index} className="whitespace-nowrap">
        {part}
      </span>
    ) : (
      part
    ),
  );

/**
 * A host name or address, with its port or without. In a narrow place it breaks after a dot or before the port, never
 * inside a label or a port number. The breaks add no character to what is copied.
 */
export const Address = ({ text }: { text: string }) => (
  <span className="[overflow-wrap:break-word]">
    {text.split(/(?<=\.)(?=\S)|(?<=^[^:]*)(?=:\d+$)/).map((part, index) => (
      <Fragment key={index}>
        {index > 0 && <wbr />}
        <Unbroken text={part} />
      </Fragment>
    ))}
  </span>
);

/** Several addresses on one line of text. */
export const Addresses = ({ of }: { of: readonly string[] }) =>
  of.map((address, index) => (
    <Fragment key={address}>
      {index > 0 && ', '}
      <Address text={address} />
    </Fragment>
  ));

/** For a list of them: `items.map(address)`. */
export const address = (text: string) => <Address text={text} />;
