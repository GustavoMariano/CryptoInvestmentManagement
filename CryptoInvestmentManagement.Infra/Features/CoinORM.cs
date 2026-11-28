using CryptoInvestmentManagement.Domain.Coins;
using Microsoft.EntityFrameworkCore;

namespace CryptoInvestmentManagement.Infra.Features;

public class CoinORM
{
    protected readonly CryptoInvestmentManagementDBContext _db;
    protected readonly DbSet<Coin> dbSet;

    public CoinORM(CryptoInvestmentManagementDBContext db)
    {
        _db = db;
        dbSet = db.Set<Coin>();
    }

    public bool Insert(Coin entity)
    {
        try
        {
            dbSet.Add(entity);
            _db.SaveChanges();
            return true;
        }
        catch (Exception ex)
        {
            throw new Exception(ex.Message);
        }
    }

    public List<Coin> GetAllCoins()
    {
        try
        {
            return dbSet.ToList<Coin>();
        }
        catch (Exception ex)
        {
            throw new Exception(ex.Message);
        }
    }

    public bool Update(int id, Coin entity)
    {
        try
        {
            var existingEntity = GetById(id);

            if (existingEntity == null)
                return false;

            _db.Entry(existingEntity).CurrentValues.SetValues(entity);
            _db.SaveChanges();
            return true;
        }
        catch (Exception ex)
        {
            throw new Exception(ex.Message);
        }
    }

    public bool Delete(int id)
    {
        try
        {
            var entity = GetById(id);

            if (entity == null)
                return false;

            dbSet.Remove(entity);
            _db.SaveChanges();
            return true;
        }
        catch (Exception ex)
        {
            throw new Exception(ex.Message);
        }
    }

    public Coin? GetById(int id)
    {
        try
        {
            return dbSet.FirstOrDefault(x => x.Id == id);
        }
        catch (Exception ex)
        {
            throw new Exception(ex.Message);
        }
    }
}
