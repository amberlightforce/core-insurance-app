/** The first 8 characters of an id: enough to tell rows apart (the full id is in the URL and the record). */
export const shortId = (id: string | null | undefined) => (id ? id.slice(0, 8) : '�');
