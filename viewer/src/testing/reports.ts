// Reports for the unit tests: the small recorded runs from ../examples, exactly as the runner
// wrote them, and one hand-made report with what none of them has: an invalid body, a lost
// reply, receipts that could not be compared, missing rows and a run that stopped early.
// The sample-100 runs are too large to import into tests; the browser check opens them.
import checkoutClean from '../../../examples/checkout-clean.json';
import checkoutDuplicate from '../../../examples/checkout-duplicate.json';
import checkoutMispost from '../../../examples/checkout-mispost.json';
import checkoutMissingField from '../../../examples/checkout-missing-field.json';
import goldClean from '../../../examples/gold-clean.json';
import goldNoGold from '../../../examples/gold-no-gold.json';
import goldRounding from '../../../examples/gold-rounding.json';
import lostReplyJson from './lost-reply.report.json';
import { Report } from '../app/report';

const asReport = (json: unknown) => json as Report;

export const recorded: Record<string, Report> = {
  'checkout-clean': asReport(checkoutClean),
  'checkout-mispost': asReport(checkoutMispost),
  'checkout-duplicate': asReport(checkoutDuplicate),
  'checkout-missing-field': asReport(checkoutMissingField),
  'gold-clean': asReport(goldClean),
  'gold-rounding': asReport(goldRounding),
  'gold-no-gold': asReport(goldNoGold),
};

export const lostReply = asReport(lostReplyJson);
