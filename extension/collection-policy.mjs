// Site requests stay suspended until a separate product decision. Rate limits
// and a successful live test do not establish permission from the provider.
export const captureConsentVersion=1;
export const restrictedSources=new Set(['Claude','ChatGPT']);
export function effectiveConnection(source,connection){
 if(!connection||!restrictedSources.has(source))return connection;
 return {...connection,enabled:connection.enabled===true&&connection.captureConsentVersion===captureConsentVersion,initialHistory:false};
}
export function automaticRequestsAllowed(source,connection){
 return !restrictedSources.has(source)&&connection?.enabled===true&&!connection.identityBlocked;
}
export function collectionNotice(source){
 return restrictedSources.has(source)?'Автоматические запросы к '+source+' отключены: используй официальный экспорт. Пассивный перехват требует отдельного включения; разрешение сервиса не подтверждено, возможна блокировка аккаунта.':'';
}
