import { provideHttpClient, withInterceptors, withXsrfConfiguration } from '@angular/common/http';
import {
  type ApplicationConfig,
  inject,
  provideAppInitializer,
  provideBrowserGlobalErrorListeners,
} from '@angular/core';
import { provideRouter } from '@angular/router';
import { provideTransloco, TranslocoService } from '@jsverse/transloco';
import { catchError, of } from 'rxjs';
import { DepartmentsService } from '@infrastructure/api/generated/departments/departments.service';
import { ApprovalApiAdapter } from '@infrastructure/api/adapters/approval-api-adapter';
import { AuditApiAdapter } from '@infrastructure/api/adapters/audit-api-adapter';
import { OrganizationApiAdapter } from '@infrastructure/api/adapters/organization-api-adapter';
import { PurchasingApiAdapter } from '@infrastructure/api/adapters/purchasing-api-adapter';
import { DepartmentApiReader } from '@infrastructure/api/adapters/department-api-reader';
import { FileApiAdapter } from '@infrastructure/api/adapters/file-api-adapter';
import { MasterDataApiAdapter } from '@infrastructure/api/adapters/master-data-api-adapter';
import { ProcurementApiAdapter } from '@infrastructure/api/adapters/procurement-api-adapter';
import { ReportApiAdapter } from '@infrastructure/api/adapters/report-api-adapter';
import { SourcingApiAdapter } from '@infrastructure/api/adapters/sourcing-api-adapter';
import { AccessLinkApiAdapter } from '@infrastructure/api/adapters/access-link-api-adapter';
import { TwoStepApiAdapter } from '@infrastructure/api/adapters/two-step-api-adapter';
import { UserAdministrationApiAdapter } from '@infrastructure/api/adapters/user-administration-api-adapter';
import { TranslocoHttpLoader } from '@infrastructure/localization/transloco-http-loader';
import type { RuntimeConfig } from '@infrastructure/runtime/runtime-config';
import { routes } from '@presentation/routes';
import {
  APPROVAL_PORT,
  AUDIT_PORT,
  ORGANIZATION_SETTINGS_PORT,
  PURCHASING_PORT,
  BUDGET_PORT,
  FILE_PORT,
  MASTER_DATA_PORT,
  REPORT_PORT,
  REQUISITION_PORT,
  ACCESS_LINK_PORT,
  SESSION_PORT,
  SOURCING_PORT,
  TWO_STEP_PORT,
  USER_ADMINISTRATION_PORT,
  USER_DIRECTORY_PORT,
} from '@presentation/state/ports';
import { apiBaseUrlInterceptor } from './api-base-url.interceptor';
import { authInterceptor } from '@infrastructure/session/auth.interceptor';
import { SessionAdapter } from '@infrastructure/session/session-adapter';
import { DEPARTMENT_READER, RUNTIME_CONFIG } from './tokens';

export function createAppConfig(runtimeConfig: RuntimeConfig): ApplicationConfig {
  return {
    providers: [
      provideBrowserGlobalErrorListeners(),
      { provide: RUNTIME_CONFIG, useValue: runtimeConfig },
      provideHttpClient(
        withXsrfConfiguration({ cookieName: 'XSRF-TOKEN', headerName: 'X-XSRF-TOKEN' }),
        withInterceptors([apiBaseUrlInterceptor, authInterceptor]),
      ),
      provideRouter(routes),
      provideTransloco({
        config: {
          availableLangs: ['pt-BR', 'en'],
          defaultLang: 'pt-BR',
          fallbackLang: 'en',
          reRenderOnLangChange: true,
          missingHandler: { useFallbackTranslation: false },
        },
        loader: TranslocoHttpLoader,
      }),
      // The first screen waits for its texts instead of painting unlabeled controls; a failure still starts the app.
      provideAppInitializer(() => {
        const transloco = inject(TranslocoService);
        return transloco.load(transloco.getActiveLang()).pipe(catchError(() => of(undefined)));
      }),
      {
        provide: DEPARTMENT_READER,
        deps: [DepartmentsService],
        useFactory: (service: DepartmentsService) => new DepartmentApiReader(service),
      },
      { provide: ACCESS_LINK_PORT, useExisting: AccessLinkApiAdapter },
      { provide: TWO_STEP_PORT, useExisting: TwoStepApiAdapter },
      { provide: SESSION_PORT, useExisting: SessionAdapter },
      { provide: MASTER_DATA_PORT, useExisting: MasterDataApiAdapter },
      { provide: REQUISITION_PORT, useExisting: ProcurementApiAdapter },
      { provide: BUDGET_PORT, useExisting: ProcurementApiAdapter },
      { provide: SOURCING_PORT, useExisting: SourcingApiAdapter },
      { provide: REPORT_PORT, useExisting: ReportApiAdapter },
      { provide: APPROVAL_PORT, useExisting: ApprovalApiAdapter },
      { provide: PURCHASING_PORT, useExisting: PurchasingApiAdapter },
      { provide: FILE_PORT, useExisting: FileApiAdapter },
      { provide: AUDIT_PORT, useExisting: AuditApiAdapter },
      { provide: ORGANIZATION_SETTINGS_PORT, useExisting: OrganizationApiAdapter },
      { provide: USER_ADMINISTRATION_PORT, useExisting: UserAdministrationApiAdapter },
      { provide: USER_DIRECTORY_PORT, useExisting: OrganizationApiAdapter },
    ],
  };
}
