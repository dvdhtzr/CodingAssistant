import { roleDisplayName } from './diagnosticsModel.ts';
import { floorRoles, hubRole } from './floorModel.ts';

export { hubRole };

/** The display name for a role the host named, or the raw name when it is one this
 * frontend does not know. An unknown actor is shown as the host recorded it rather than
 * being folded into a role it may not be. */
export function roleDisplayNameOrRaw(role: string): string {
  return (floorRoles as readonly string[]).includes(role)
    ? roleDisplayName[role as (typeof floorRoles)[number]]
    : role;
}
