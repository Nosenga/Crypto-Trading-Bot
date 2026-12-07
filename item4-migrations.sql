BEGIN TRANSACTION;

DROP INDEX "IX_Signals_Symbol_Source_CandleTimestamp";

CREATE UNIQUE INDEX "IX_Signals_Symbol_Source_Type_CandleTimestamp" ON "Signals" ("Symbol", "Source", "Type", "CandleTimestamp");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261207101500_AddSignalTypeToDeduplicationIndex', '8.0.0');

COMMIT;

BEGIN TRANSACTION;

ALTER TABLE "Signals" ADD "RejectionReason" TEXT NULL;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261207101600_AddSignalRejectionReason', '8.0.0');

COMMIT;

