/** The first letter of the first and of the last name. Words that are not names, such as "(demo)", are passed over. */
export const initials = (name: string) => {
  const names = name.split(/\s+/).filter((part) => /^[\p{L}\p{N}]/u.test(part));
  return [names[0], names.length > 1 ? names.at(-1) : undefined].map((part) => part?.[0]?.toUpperCase()).join('');
};
