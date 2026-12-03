import { createElement } from 'react';

import { MoneyCell, type DataColumn } from '../../../design-system';

/**
 * A money column whose currency is the row's own (a definition is reconciled per currency, so rows differ).
 * `moneyColumn` takes one fixed currency for the whole column, which would mislabel non-EUR rows.
 */
export function rowMoneyColumn<Row>(
  id: string,
  header: string,
  accessor: (row: Row) => string,
  currencyOf: (row: Row) => string,
  options: { size?: number; adverse?: (row: Row) => boolean } = {},
): DataColumn<Row> {
  return {
    id,
    header,
    accessorFn: (row) => Number(accessor(row)),
    cell: (context) =>
      createElement(MoneyCell, {
        value: accessor(context.row.original),
        currency: currencyOf(context.row.original),
        ...(options.adverse ? { adverse: options.adverse(context.row.original) } : {}),
      }),
    meta: { label: header, cellType: 'money', align: 'end' },
    ...(options.size !== undefined ? { size: options.size } : {}),
  };
}

/** A difference is adverse unless it is exactly zero. */
export const isDifference = (value: string): boolean => Number(value) !== 0;
