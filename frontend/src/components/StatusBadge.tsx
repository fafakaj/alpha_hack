import { Status } from '@alfalab/core-components/status';
import { STATUS_LABEL, STATUS_TONE } from '../domain/status';
import type { AppStatus } from '../domain/types';

export function StatusBadge({ status }: { status: AppStatus }) {
  return (
    <Status color={STATUS_TONE[status]} view="soft">
      {STATUS_LABEL[status]}
    </Status>
  );
}
