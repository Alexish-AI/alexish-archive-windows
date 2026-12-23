ALTER TABLE archive.model_jobs DROP CONSTRAINT model_jobs_task_check;
ALTER TABLE archive.model_jobs ADD CONSTRAINT model_jobs_task_check CHECK (task IN ('projects','memory','classify','classify-chats','vision'));

ALTER TABLE archive.model_schedules DROP CONSTRAINT model_schedules_task_check;
ALTER TABLE archive.model_schedules ADD CONSTRAINT model_schedules_task_check CHECK (task IN ('projects','memory','vision'));
