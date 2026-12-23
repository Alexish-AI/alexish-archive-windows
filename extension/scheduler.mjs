// Operational state is durable. This module performs no networking and is tested with an artificial clock.
export function initialState(){return {queue:[],completed:[],enumerated:false,discovered:0,saved:0,pausedUntil:0,manualPause:false,reason:'',restrictions:0,requests:[],leaseUntil:0,lastRequest:0};}
export const policy={gap:30_000,hour:120,day:1000,lease:120_000};
export function reserve(state,now,limits=policy){
  state.requests=state.requests.filter(t=>t>now-86400000);
  if(state.manualPause||now<state.pausedUntil||now<state.leaseUntil||now-state.lastRequest<limits.gap)return null;
  if(state.requests.length>=limits.day||state.requests.filter(t=>t>now-3600000).length>=limits.hour)return null;
  const task=state.queue.find(t=>!t.done);if(!task)return null;
  state.requests.push(now);state.lastRequest=now;state.leaseUntil=now+limits.lease;return task;
}
export function outcome(state,task,response,now){
  state.leaseUntil=0;
  if(response.challenge||response.formatError||response.status===401||response.status===403){state.manualPause=true;state.reason=response.challenge?'Сайт требует проверку браузера':response.formatError?'Формат источника изменился; нужен исправленный адаптер':'Нужен вход или проверка доступа';return false;}
  if(response.status===404){task.done=true;state.missing=(state.missing||0)+1;state.reason='Некоторые беседы недоступны в источнике';return false;}
  if(response.status===429){state.restrictions++;const periods=[3600000,21600000,86400000];if(state.restrictions>periods.length)state.manualPause=true;state.pausedUntil=Math.max(now+(periods[Math.min(state.restrictions-1,2)]),retryAfter(response.retryAfter,now));state.reason='Ограничение частоты запросов';return false;}
  if(response.status<200||response.status>=300){state.pausedUntil=now+3600000;state.reason='Запрос не завершён: '+response.status;return false;}
  task.done=true;state.reason='';return true;
}
export function retryAfter(header,now){if(!header)return 0;const number=Number(header);if(Number.isFinite(number)&&number>=0)return now+number*1000;const date=Date.parse(header);return Number.isFinite(date)?date:0;}
export function addTask(state,task,priority=false){if(state.queue.some(t=>t.key===task.key))return;priority?state.queue.unshift(task):state.queue.push(task);}
export function resume(state,now){if(now<state.pausedUntil)throw Error('Пауза источника ещё не закончилась');state.manualPause=false;state.reason='';}
