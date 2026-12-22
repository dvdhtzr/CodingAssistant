import { test } from 'node:test';
import assert from 'node:assert/strict';
import { evidenceLabel, verificationLabels } from '../src/product/qualityModel.ts';

test('quality presentation keeps verification boundaries human-readable', () => {
  assert.equal(verificationLabels.buildStatus, 'Build');
  assert.equal(verificationLabels.staticReviewStatus, 'Static review');
  assert.equal(evidenceLabel('NOT_VERIFIED'), 'Not Verified');
  assert.equal(evidenceLabel('NO_QUALIFIED_PROFILE'), 'No Qualified Profile');
  assert.equal(evidenceLabel(null), 'Unavailable');
});
