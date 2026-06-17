// src/Dashboard.tsx
import React from 'react';
import { Card, CardContent, CardHeader, Grid, Typography } from '@mui/material';
import { Title } from 'react-admin';

export const Homepage: React.FC = () => {
    return (
        <Card sx={{ mt: 2, p: 2 }}>
            {/* Title updates the browser tab and page header subtitle */}
            <Title title="Painel de Controle" />
            
            <CardHeader title="Visão Geral do Painel" />
            
            <CardContent>
                <Typography variant="body1" sx={{ mb: 4 }}>
                    Bem-vindo ao painel de administração! Aqui você pode monitorar as principais métricas e acessar as funcionalidades de gerenciamento.
                </Typography>

                <Grid container spacing={3}>
                    {/* Stat Card 1 */}
                    <Grid item xs={12} sm={4}>
                        <Card sx={{ backgroundColor: '#f5f5f5' }}>
                            <CardContent>
                                <Typography color="textSecondary" gutterBottom>
                                    Usuários Ativos
                                </Typography>
                                <Typography variant="h4" component="h2">
                                    1.245
                                </Typography>
                            </CardContent>
                        </Card>
                    </Grid>

                    {/* Stat Card 2 */}
                    <Grid item xs={12} sm={4}>
                        <Card sx={{ backgroundColor: '#f5f5f5' }}>
                            <CardContent>
                                <Typography color="textSecondary" gutterBottom>
                                    Receita Mensal
                                </Typography>
                                <Typography variant="h4" component="h2">
                                    $14.230
                                </Typography>
                            </CardContent>
                        </Card>
                    </Grid>

                    {/* Stat Card 3 */}
                    <Grid item xs={12} sm={4}>
                        <Card sx={{ backgroundColor: '#f5f5f5' }}>
                            <CardContent>
                                <Typography color="textSecondary" gutterBottom>
                                    Pedidos Pendentes
                                </Typography>
                                <Typography variant="h4" component="h2">
                                    28
                                </Typography>
                            </CardContent>
                        </Card>
                    </Grid>
                </Grid>
            </CardContent>
        </Card>
    );
};
