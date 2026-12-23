-- Earlier queued jobs did not record the exact scope approved at submission.
-- Leave them paused until an explicit new job is created with the approved scope.
ALTER TABLE archive.model_jobs ADD COLUMN review_stamp text CHECK (review_stamp IS NULL OR char_length(review_stamp)=64);
UPDATE archive.model_jobs SET state='paused',error='Для задачи нужно подтвердить область доступа заново.'
WHERE state IN ('queued','running');
