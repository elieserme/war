import {applySchedule, creditIndex, offerSchedule} from './payment-plan';

const schedule = [
  {paymentTermId: 'term', name: '15/45', dueDate: '2027-01-16', amount: '25.00'},
  {paymentTermId: 'term', name: '15/45', dueDate: '2027-02-15', amount: '75.00'},
];
const proposal = {schedule, scheduleWeights: ['25.0000', '75.0000']};

it('allocates only the financed balance, preserving the down payment', () => {
  const offered = offerSchedule(proposal, '79.98', 2)!;
  expect(offered.map(due => due.amount)).toEqual(['20.00', '59.98']);
  const down = {paymentMethodId: 'pix', amount: '20.02', installments: 1};
  const credit = {paymentMethodId: 'credit', amount: '79.98', firstDueDate: '2027-01-30'};
  expect(applySchedule([down, credit], 1, offered)).toEqual([down, {...credit, installments: 2, firstDueDate: null, schedule: offered}]);
  expect(schedule[0].amount).toBe('25.00');
});

it('rejects ambiguous, unpriced and zero-cent schedules', () => {
  expect(creditIndex([{kind: 'store_credit'}, {kind: 'bank_slip'}])).toBe(-1);
  expect(creditIndex([{kind: 'pix'}, {kind: 'bank_slip'}])).toBe(1);
  expect(offerSchedule({schedule}, '80.00', 2)).toBeNull();
  expect(offerSchedule({schedule}, '100.00', 2)).toEqual(schedule);
  expect(offerSchedule(proposal, '0.01', 2)).toBeNull();
  expect(offerSchedule(proposal, '80.00', 1)).toBeNull();
});
