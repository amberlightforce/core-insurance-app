/** JSON-pointer helpers (RFC 6901) for the draft document. */

export type Json = null | boolean | number | string | Json[] | JsonObject;

export interface JsonObject {
  [key: string]: Json;
}

const escape = (token: string) => token.replace(/~/g, '~0').replace(/\//g, '~1');

export const pointer = (...tokens: (string | number)[]) =>
  tokens.map((t) => `/${escape(String(t))}`).join('');

export function getAt(root: Json, path: string[]): Json | undefined {
  let node: Json | undefined = root;
  for (const token of path) {
    if (node === null || typeof node !== 'object') return undefined;
    node = Array.isArray(node) ? node[Number(token)] : node[token];
  }
  return node;
}
