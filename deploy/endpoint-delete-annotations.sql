-- BaseAuth permission for DELETE /api/TherapistAnnotations/{id}. Idempotent; run once per database:
--   docker exec -i neurovox-postgres psql -U neurovox -d NeuroVoxDb < deploy/endpoint-delete-annotations.sql
-- Every role that may create annotations (POST) may also take its own back.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(),'Deleting','DELETE','Delete TherapistAnnotations','DELETE.Deleting.DeleteTherapistAnnotations',"MenuId",now(),true,false
FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostTherapistAnnotations'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" WHERE "Code"='DELETE.Deleting.DeleteTherapistAnnotations');

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='POST.Writing.PostTherapistAnnotations'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code"='DELETE.Deleting.DeleteTherapistAnnotations'
ON CONFLICT DO NOTHING;

-- PUT /api/SpeechRecordings/{id}/transcript: same roles as annotating.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(),'Updating','PUT','Put SpeechRecordingTranscript','PUT.Updating.PutSpeechRecordingTranscript',"MenuId",now(),true,false
FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostTherapistAnnotations'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" WHERE "Code"='PUT.Updating.PutSpeechRecordingTranscript');

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='POST.Writing.PostTherapistAnnotations'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code"='PUT.Updating.PutSpeechRecordingTranscript'
ON CONFLICT DO NOTHING;

-- GET/PUT /api/AphasiaRatings/by-recording/{id}: same roles as annotating.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(), v.at, v.ht, v.def, v.code, p."MenuId", now(), true, false
FROM auth."Endpoints" p,
     (VALUES ('Reading','GET','Get AphasiaRatings','GET.Reading.GetAphasiaRatings'),
             ('Updating','PUT','Put AphasiaRatings','PUT.Updating.PutAphasiaRatings')) AS v(at,ht,def,code)
WHERE p."Code"='POST.Writing.PostTherapistAnnotations'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" e WHERE e."Code"=v.code);

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='POST.Writing.PostTherapistAnnotations'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code" IN ('GET.Reading.GetAphasiaRatings','PUT.Updating.PutAphasiaRatings')
ON CONFLICT DO NOTHING;

-- PUT /api/SpeechRecordings/{id}/doctor-segments: same roles as annotating.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(),'Updating','PUT','Put SpeechRecordingDoctorSegments','PUT.Updating.PutSpeechRecordingDoctorSegments',"MenuId",now(),true,false
FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostTherapistAnnotations'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" WHERE "Code"='PUT.Updating.PutSpeechRecordingDoctorSegments');

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='POST.Writing.PostTherapistAnnotations'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code"='PUT.Updating.PutSpeechRecordingDoctorSegments'
ON CONFLICT DO NOTHING;

-- Transcript history, bulk replace, corrections, readiness and dataset export (idempotent).

-- GET Get SpeechRecordingRevisions: roles copied from POST.Writing.PostTherapistAnnotations.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(),'Reading','GET','Get SpeechRecordingRevisions','GET.Reading.GetSpeechRecordingRevisions',"MenuId",now(),true,false
FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostTherapistAnnotations'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" WHERE "Code"='GET.Reading.GetSpeechRecordingRevisions');

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='POST.Writing.PostTherapistAnnotations'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code"='GET.Reading.GetSpeechRecordingRevisions'
ON CONFLICT DO NOTHING;

-- POST Post SpeechRecordingRestore: roles copied from POST.Writing.PostTherapistAnnotations.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(),'Writing','POST','Post SpeechRecordingRestore','POST.Writing.PostSpeechRecordingRestore',"MenuId",now(),true,false
FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostTherapistAnnotations'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostSpeechRecordingRestore');

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='POST.Writing.PostTherapistAnnotations'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code"='POST.Writing.PostSpeechRecordingRestore'
ON CONFLICT DO NOTHING;

-- POST Post SpeechRecordingReplace: roles copied from POST.Writing.PostTherapistAnnotations.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(),'Writing','POST','Post SpeechRecordingReplace','POST.Writing.PostSpeechRecordingReplace',"MenuId",now(),true,false
FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostTherapistAnnotations'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostSpeechRecordingReplace');

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='POST.Writing.PostTherapistAnnotations'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code"='POST.Writing.PostSpeechRecordingReplace'
ON CONFLICT DO NOTHING;

-- GET Get SpeechRecordingCorrections: roles copied from POST.Writing.PostTherapistAnnotations.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(),'Reading','GET','Get SpeechRecordingCorrections','GET.Reading.GetSpeechRecordingCorrections',"MenuId",now(),true,false
FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostTherapistAnnotations'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" WHERE "Code"='GET.Reading.GetSpeechRecordingCorrections');

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='POST.Writing.PostTherapistAnnotations'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code"='GET.Reading.GetSpeechRecordingCorrections'
ON CONFLICT DO NOTHING;

-- GET Get TrainingReadiness: roles copied from GET.Reading.GetTraining.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(),'Reading','GET','Get TrainingReadiness','GET.Reading.GetTrainingReadiness',"MenuId",now(),true,false
FROM auth."Endpoints" WHERE "Code"='GET.Reading.GetTraining'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" WHERE "Code"='GET.Reading.GetTrainingReadiness');

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='GET.Reading.GetTraining'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code"='GET.Reading.GetTrainingReadiness'
ON CONFLICT DO NOTHING;

-- GET Get TrainingSttDataset: roles copied from POST.Writing.PostTraining.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(),'Reading','GET','Get TrainingSttDataset','GET.Reading.GetTrainingSttDataset',"MenuId",now(),true,false
FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostTraining'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" WHERE "Code"='GET.Reading.GetTrainingSttDataset');

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='POST.Writing.PostTraining'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code"='GET.Reading.GetTrainingSttDataset'
ON CONFLICT DO NOTHING;

-- POST Post SpeechRecordingSegment: roles copied from POST.Writing.PostTherapistAnnotations.
INSERT INTO auth."Endpoints" ("Id","ActionType","HttpType","Definition","Code","MenuId","RowCreatedDate","RowIsActive","RowIsDeleted")
SELECT gen_random_uuid(),'Writing','POST','Post SpeechRecordingSegment','POST.Writing.PostSpeechRecordingSegment',"MenuId",now(),true,false
FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostTherapistAnnotations'
  AND NOT EXISTS (SELECT 1 FROM auth."Endpoints" WHERE "Code"='POST.Writing.PostSpeechRecordingSegment');

INSERT INTO auth."AppRoleEndpoint" ("EndpointsId","RolesId")
SELECT d."Id", x."RolesId"
FROM auth."Endpoints" d
JOIN auth."Endpoints" p ON p."Code"='POST.Writing.PostTherapistAnnotations'
JOIN auth."AppRoleEndpoint" x ON x."EndpointsId"=p."Id"
WHERE d."Code"='POST.Writing.PostSpeechRecordingSegment'
ON CONFLICT DO NOTHING;
