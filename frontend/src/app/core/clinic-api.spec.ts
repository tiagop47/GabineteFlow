import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ClinicApi } from './clinic-api';

describe('ClinicApi', () => {
  it('envia os campos públicos na criação de uma máquina', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const api = TestBed.inject(ClinicApi);
    const http = TestBed.inject(HttpTestingController);

    api
      .saveEquipment(
        { name: 'Laser', active: true, published: true, publicDescription: 'Terapia laser' },
        null,
      )
      .subscribe();

    const request = http.expectOne({ url: '/api/equipment', method: 'POST' });
    expect(request.request.body).toEqual({
      name: 'Laser',
      published: true,
      publicDescription: 'Terapia laser',
    });
    request.flush({ id: 'laser', version: 1, active: true, ...request.request.body });
    http.verify();
  });
});
