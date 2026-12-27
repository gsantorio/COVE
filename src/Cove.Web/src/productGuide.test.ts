import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client';
import { PERMISSIONS, rolesWith } from './lib/access';
import { label } from './lib/format';
import { INSTANCE_AREAS, menuFor } from './lib/menu';

// What COVE AI tells people about the pages of COVE. The text lives with the server, which sends it to the provider.
const guide = readFileSync('../Cove.Api/Assistant/product-guide.md', 'utf8');
/** The entries under one heading: "Name: what it is". */
const under = (heading: string) =>
  [
    ...(guide.split(/\n\n(?=[A-Z])/).find((part) => part.startsWith(`${heading}\n`)) ?? '').matchAll(
      /^([A-Z][\w -]*): /gm,
    ),
  ].map(([, name]) => name);

const everyone = {
  roles: [...new Set(PERMISSIONS.flatMap((permission) => rolesWith(permission)))],
  sites: [{}, {}],
  account: { instanceAdministrator: true },
} as unknown as Schemas['Me'];

describe('the product guide of COVE AI', () => {
  const { main, more } = menuFor(everyone);

  it('has every page of the menu, under the name and in the group the menu has', () => {
    expect(under('MAIN PAGES')).toEqual(main.map(({ name }) => name));
    expect(more.map(({ title }) => title)).toEqual(['Work', 'Records', 'Admin']);
    for (const { title, areas } of more)
      expect(under(`MORE → ${title.toUpperCase()}`), title).toEqual(areas.map(({ name }) => name));
  });

  it('has the pages of the whole installation and those outside the menu groups', () => {
    expect(under('MORE → ADMIN')).toEqual(expect.arrayContaining(INSTANCE_AREAS.map(({ name }) => name)));
    expect(under('OUTSIDE THOSE LISTS')).toEqual(['COVE AI', 'About', 'Profile']);
  });

  it('calls the roles what the console calls them', () => {
    for (const role of everyone.roles) expect(guide.toLowerCase()).toContain(label(role).toLowerCase());
  });
});
